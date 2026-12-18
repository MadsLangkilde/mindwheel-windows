using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Structure;
using MindWheel.Tests.Shared;

namespace MindWheel.Integration.Tests;

/// <summary>Updating MindWheel (engine-host.md, Updating MindWheel): the engine's app.update.* go through the window's updater.</summary>
public class RealEngineUpdateTests
{
    [EngineFact]
    public async Task AnUpdateIsCheckedAndInstalledThroughTheWindow()
    {
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost();
        var updater = releases.Updater("0.3.0", host);
        await using var f = new EngineFixture(updater: updater, appVersion: "0.3.0");
        await f.StartAsync();

        var check = await f.Rpc.CallAsync("app.update.check");
        Assert.Equal("0.3.0", check.Str("running"));
        Assert.True(check.Bool("available"));
        Assert.Equal("0.4.0", check.Obj("latest").Str("version"));
        Assert.Equal(["Cards pulse while they work"], check.Obj("latest").Strings("notes"));
        Assert.True(check.Bool("canInstall"));
        Assert.Equal("idle", check.Str("state"));

        var started = await f.Rpc.CallAsync("app.update.install", Wire.Of(("version", "0.4.0")));
        Assert.True(started.Bool("started"));
        Assert.Equal("0.4.0", started.Str("version"));

        // The window downloads and checks it, starts the setup file silently and quits; the engine heard every step.
        await EngineFixture.Until(() => host.Quits == 1, TimeSpan.FromSeconds(10), () => $"started {host.Started.Count}, last {updater.Last}");
        var (file, arguments) = Assert.Single(host.Started);
        Assert.EndsWith("MindWheel-Setup-0.4.0-x64.exe", file);
        Assert.Contains("/VERYSILENT", arguments);
        Assert.Contains("/UPDATE=1", arguments);
        var state = "";
        for (var i = 0; i < 100 && state != "restarting"; i++)
        {
            state = (await f.Rpc.CallAsync("app.update.check")).Str("state") ?? "";
            if (state != "restarting") await Task.Delay(50);
        }
        Assert.Equal("restarting", state);
    }

    [EngineFact]
    public async Task AnUpdateThatCantBeInstalledSaysWhy()
    {
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost { Cannot = "This MindWheel wasn't installed with its setup file (a development build), so it doesn't update itself." };
        await using var f = new EngineFixture(updater: releases.Updater("0.3.0", host), appVersion: "0.3.0");
        await f.StartAsync();

        var check = await f.Rpc.CallAsync("app.update.check");
        Assert.False(check.Bool("canInstall"));
        Assert.Contains("development build", check.Str("reason"));
        var e = await Assert.ThrowsAsync<MindWheel.Client.Protocol.RemoteException>(() => f.Rpc.CallAsync("app.update.install", Wire.Of(("version", "0.4.0"))));
        Assert.Equal("unavailable", e.Code);
        Assert.Empty(host.Started);
    }
}
