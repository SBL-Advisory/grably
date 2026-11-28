using Grably.Core.Recording;

namespace Grably.Tests.Core;

public class DeviceChoiceTests
{
    private static readonly string[] Connected = ["usb-mic", "laptop-array"];

    [Fact]
    public void A_connected_chosen_device_is_used()
    {
        Assert.Equal("laptop-array", DeviceChoice.Resolve("laptop-array", Connected, "usb-mic"));
    }

    [Fact]
    public void No_choice_means_the_windows_default()
    {
        Assert.Equal("usb-mic", DeviceChoice.Resolve(null, Connected, "usb-mic"));
    }

    [Fact]
    public void An_unplugged_chosen_device_falls_back_to_the_default()
    {
        Assert.Equal("laptop-array", DeviceChoice.Resolve("headset-gone", Connected, "laptop-array"));
    }

    [Fact]
    public void Without_a_default_any_connected_device_is_used()
    {
        Assert.Equal("usb-mic", DeviceChoice.Resolve("headset-gone", Connected, defaultId: null));
    }

    [Fact]
    public void Nothing_connected_gives_no_device()
    {
        Assert.Null(DeviceChoice.Resolve(null, [], defaultId: null));
    }

    [Theory]
    [InlineData(true, false, true, true)] // the microphone failed: keep it on for next time
    [InlineData(false, true, false, true)] // turned on by the user
    [InlineData(true, false, false, false)] // turned off by the user
    [InlineData(false, false, true, false)] // was off, failed anyway: stays off
    public void A_switch_turned_off_by_a_failure_is_not_remembered(bool saved, bool chosen, bool failed, bool expected)
    {
        Assert.Equal(expected, DeviceChoice.Remembered(saved, chosen, failed));
    }
}
