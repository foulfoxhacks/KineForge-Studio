// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.Json;
using KineForge.Spatial.Contracts;

namespace KineForge.Speech;

/// <summary>Installs, verifies and removes catalog models in one folder. A model is only usable when its
/// SHA-256 matches the catalog. Verification is cached in a sidecar file keyed by size and write time,
/// so a 466 MB model is hashed once, not on every load.</summary>
public sealed class ModelStore
{
    private readonly HttpClient? _http;
    public string Directory { get; }

    public ModelStore(string directory, HttpClient? http = null)
    {
        Directory = directory;
        _http = http;
    }

    public string PathOf(ModelEntry m) => Path.Combine(Directory, m.FileName);
    private string SidecarOf(ModelEntry m) => PathOf(m) + ".verified";
    private string PartialOf(ModelEntry m) => PathOf(m) + ".partial";

    /// <summary>Installed means present with the catalog size. The hash is checked by <see cref="VerifyAsync"/>
    /// before use.</summary>
    public bool IsInstalled(ModelEntry m)
    {
        var fi = new FileInfo(PathOf(m));
        return fi.Exists && fi.Length == m.SizeBytes;
    }

    public IReadOnlyList<SpeechModelInfo> List() =>
        ModelCatalog.All.Select(m => new SpeechModelInfo(m.Id, m.DisplayName, m.Languages, m.SizeBytes, m.Sha256,
            ModelCatalog.License, IsInstalled(m), m.DownloadUrl)).ToList();

    /// <summary>Checks the file against the catalog hash. Uses the cached result when the file has not
    /// changed since it was last hashed.</summary>
    public async Task<CommandResult> VerifyAsync(ModelEntry m, CancellationToken ct)
    {
        var path = PathOf(m);
        var fi = new FileInfo(path);
        if (!fi.Exists) return CommandResult.Unavailable($"Model '{m.Id}' is not installed.");
        if (fi.Length != m.SizeBytes)
            return CommandResult.Failed($"Model '{m.Id}' has the wrong size ({fi.Length} bytes, expected {m.SizeBytes}). Reinstall it.");
        if (ReadSidecar(m) is { } s && s.Size == fi.Length && s.WriteTicks == fi.LastWriteTimeUtc.Ticks
            && string.Equals(s.Sha256, m.Sha256, StringComparison.OrdinalIgnoreCase))
            return CommandResult.Ok;

        string hash;
        await using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
        if (!string.Equals(hash, m.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(SidecarOf(m));
            return CommandResult.Failed($"Model '{m.Id}' failed its SHA-256 check. Reinstall it.");
        }
        WriteSidecar(m, fi);
        return CommandResult.Ok;
    }

    /// <summary>Downloads a model (explicit user action only), hashing while it streams. The file only
    /// appears under its real name after size and SHA-256 match.</summary>
    public async Task<CommandResult> InstallAsync(ModelEntry m, IProgress<double>? progress, CancellationToken ct)
    {
        if (_http == null) return CommandResult.Unsupported("Downloads are not available in this process.");
        System.IO.Directory.CreateDirectory(Directory);
        if (IsInstalled(m))
        {
            var v = await VerifyAsync(m, ct).ConfigureAwait(false);
            if (v.Succeeded) { progress?.Report(1); return CommandResult.Ok; }
        }
        var partial = PartialOf(m);
        try
        {
            using var resp = await _http.GetAsync(m.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return CommandResult.Failed($"Download of '{m.Id}' failed: HTTP {(int)resp.StatusCode}.");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
            {
                var buf = new byte[1 << 20];
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    done += n;
                    if (done > m.SizeBytes) break;
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    progress?.Report((double)done / m.SizeBytes);
                }
            }
            if (done != m.SizeBytes)
            {
                TryDelete(partial);
                return CommandResult.Failed($"Download of '{m.Id}' has the wrong size ({done} bytes, expected {m.SizeBytes}).");
            }
            var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (!string.Equals(hash, m.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partial);
                return CommandResult.Failed($"Download of '{m.Id}' failed its SHA-256 check; the file was discarded.");
            }
            File.Move(partial, PathOf(m), overwrite: true);
            WriteSidecar(m, new FileInfo(PathOf(m)));
            progress?.Report(1);
            return CommandResult.Ok;
        }
        catch (OperationCanceledException)
        {
            TryDelete(partial);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            TryDelete(partial);
            return CommandResult.Failed($"Download of '{m.Id}' failed: {ex.Message}");
        }
    }

    public CommandResult Remove(ModelEntry m)
    {
        try
        {
            File.Delete(PathOf(m));
            TryDelete(SidecarOf(m));
            TryDelete(PartialOf(m));
            return CommandResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failed($"Could not remove '{m.Id}': {ex.Message}");
        }
    }

    private sealed record Sidecar(long Size, long WriteTicks, string Sha256);

    private Sidecar? ReadSidecar(ModelEntry m)
    {
        try { return JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(SidecarOf(m))); }
        catch { return null; }
    }

    private void WriteSidecar(ModelEntry m, FileInfo fi)
    {
        try { File.WriteAllText(SidecarOf(m), JsonSerializer.Serialize(new Sidecar(fi.Length, fi.LastWriteTimeUtc.Ticks, m.Sha256))); }
        catch (IOException) { /* only a cache */ }
    }

    private static void TryDelete(string p)
    {
        try { File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
