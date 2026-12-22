// SPDX-License-Identifier: Apache-2.0
// Example KineForge plugin: logs hip height once per second.
using KineForge.Plugin.Sdk;

await using var client = await PluginClient.ConnectAsync();
var hello = await client.HelloAsync();
await client.LogAsync($"Hip Height Logger connected; granted: {hello["granted"]?.ToJsonString()}");
while (true)
{
    var pose = await client.ReadPoseAsync();
    if (pose["ok"]?.GetValue<bool>() == true)
    {
        var hips = pose["joints"]?[4];
        float y = hips?["position"]?[1]?.GetValue<float>() ?? float.NaN;
        await client.LogAsync($"hips {y:0.000} m ({hips?["source"]}){(pose["simulated"]?.GetValue<bool>() == true ? " [simulated]" : "")}");
    }
    else
    {
        await client.LogAsync("engine not running");
    }
    await Task.Delay(1000);
}
