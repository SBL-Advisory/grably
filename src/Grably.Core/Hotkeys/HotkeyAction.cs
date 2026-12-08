namespace Grably.Core.Hotkeys;

/// <summary>Everything a global hotkey can trigger.</summary>
public enum HotkeyAction
{
    CaptureRegion,
    CaptureFullScreen,
    CaptureActiveWindow,
    ScrollingCapture,
    CaptureText,
    ToggleRecording,

    /// <summary>Only registered while a recording is running, so it does not block the key combination otherwise.</summary>
    PauseRecording,

    /// <summary>Pick an area and stream it live (to YouTube by default).</summary>
    GoLive,

    /// <summary>Capture the area picked last time again, without the overlay.</summary>
    RepeatLastArea,

    /// <summary>Capture an area of the user's own fixed size, carried by the pointer.</summary>
    CaptureFixedSize,

    /// <summary>Copy the colour of a pixel on the screen.</summary>
    PickColour,

    /// <summary>Measure on the screen in pixels.</summary>
    Measure,

    /// <summary>Pick an area and pin it on the screen (nothing is saved).</summary>
    CaptureAndPin,

    /// <summary>Start a step capture (a picture at every click, made into one guide), or finish the one running.</summary>
    StepCapture,

    /// <summary>Only registered while a recording is running: draw on the screen, or stop drawing.</summary>
    ToggleDraw,
}
