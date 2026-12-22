// SPDX-License-Identifier: Apache-2.0
// Whisper ggml models. Nothing here is bundled: a model is downloaded only when the user asks for it,
// and its SHA-256 is checked before it is used. Sizes and hashes were computed by downloading each
// file from the pinned revision below (2026-12-22) and match the Hugging Face LFS records.
namespace KineForge.Speech;

public sealed record ModelEntry(
    string Id, string DisplayName, string FileName, bool EnglishOnly, long SizeBytes, string Sha256)
{
    public string Languages => EnglishOnly ? "en" : "multilingual (99 languages)";
    public string DownloadUrl => ModelCatalog.BaseUrl + FileName;
}

public static class ModelCatalog
{
    /// <summary>Official whisper.cpp model repository, pinned to one commit so a file can never change
    /// under a hash.</summary>
    public const string Repository = "https://huggingface.co/ggerganov/whisper.cpp";
    public const string Revision = "5359861c739e955e79d9a303bcbc70fb988958b1";
    public const string BaseUrl = Repository + "/resolve/" + Revision + "/";
    /// <summary>OpenAI Whisper weights (MIT), converted to ggml by the whisper.cpp project (MIT).</summary>
    public const string License = "MIT";

    public static IReadOnlyList<ModelEntry> All { get; } =
    [
        new("tiny", "Whisper tiny", "ggml-tiny.bin", false, 77_691_713, "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21"),
        new("tiny.en", "Whisper tiny (English)", "ggml-tiny.en.bin", true, 77_704_715, "921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f"),
        new("tiny-q5_1", "Whisper tiny, 5-bit", "ggml-tiny-q5_1.bin", false, 32_152_673, "818710568da3ca15689e31a743197b520007872ff9576237bda97bd1b469c3d7"),
        new("base", "Whisper base", "ggml-base.bin", false, 147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
        new("base.en", "Whisper base (English)", "ggml-base.en.bin", true, 147_964_211, "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002"),
        new("base-q5_1", "Whisper base, 5-bit", "ggml-base-q5_1.bin", false, 59_707_625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"),
        new("small", "Whisper small", "ggml-small.bin", false, 487_601_967, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
        new("small.en", "Whisper small (English)", "ggml-small.en.bin", true, 487_614_201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d"),
        new("small-q5_1", "Whisper small, 5-bit", "ggml-small-q5_1.bin", false, 190_085_487, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
    ];

    public static ModelEntry? Find(string id) => All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
}
