using System.Text.Json;
using Paddock.Core.Models;
using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class DisplayLayoutsTests
{
    [Fact]
    public void RemoteClampAndRestartPreserveLocalBoundsAndRemoteEdits()
    {
        var pad = new PaddockModel { X = 1922, Y = 34, Width = 321.33, Height = 354, Locked = true };
        Assert.True(DisplayLayouts.Switch(pad, "4k"));
        Assert.True(DisplayLayouts.Switch(pad, "1080p"));
        new LayoutEngine().ClampToBounds(pad, LayoutBounds.FromSize(1280, 680));
        Assert.True(pad.X + pad.Width <= 1280);
        pad.X = 77;
        pad.Width = 255;
        pad.ListView = true;
        pad.Icons.Add(new IconEntry { DesktopPath = "remote.pdf" });
        var options = SettingsService.SerializerOptions;
        pad = JsonSerializer.Deserialize<PaddockModel>(JsonSerializer.Serialize(pad, options), options)!;
        Assert.True(DisplayLayouts.Switch(pad, "4k"));
        Assert.Equal((1922d, 34d, 321.33, 354d), (pad.X, pad.Y, pad.Width, pad.Height));
        Assert.True(pad.Locked && pad.ListView);
        Assert.Equal("remote.pdf", Assert.Single(pad.Icons).DesktopPath);
        DisplayLayouts.Switch(pad, "1080p");
        Assert.Equal((77d, 255d), (pad.X, pad.Width));
    }

    [Fact]
    public void RepeatedAndIntermediateModesNeverOverwriteTheLatestManualPosition()
    {
        var pad = new PaddockModel { X = -820, IsRolledUp = true };
        DisplayLayouts.Switch(pad, "dual");
        pad.X = -901.25;
        Assert.False(DisplayLayouts.Switch(pad, "dual"));
        Assert.False(DisplayLayouts.Switch(pad, ""));
        for (int i = 0; i < 20; i++)
        {
            DisplayLayouts.Switch(pad, "single");
            pad.X = 50;
            DisplayLayouts.Switch(pad, "scaled");
            pad.X = 10;
            DisplayLayouts.Switch(pad, "dual");
            Assert.Equal(-901.25, pad.X);
            Assert.True(pad.IsRolledUp);
            Assert.Equal(2, pad.OtherDisplays!.Count);
        }
    }
}
