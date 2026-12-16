using WindowsTools.Modules.Capture.Annotations;
using WindowsTools.Modules.Capture.Media;
using WindowsTools.Modules.Capture.Recording;
using Xunit;

namespace WindowsTools.Modules.Capture.Tests;

/// <summary>Tests annotation undo/redo, recording state transitions, trim range validation, and media quality clamping.</summary>
public sealed class CaptureControllersTests
{
    /// <summary>Verifies annotation Add, Undo, and Redo stack transitions.</summary>
    [Fact]
    public void AnnotationEditorUndoAndRedoWorksCorrectly()
    {
        var editor = new AnnotationEditorController();
        var item = new AnnotationItem("1", AnnotationTool.Rectangle, 10, 10, 50, 50, "#FF0000");

        editor.Add(item);
        Assert.Single(editor.Items);

        Assert.True(editor.Undo());
        Assert.Empty(editor.Items);

        Assert.True(editor.Redo());
        Assert.Single(editor.Items);
    }

    /// <summary>Verifies recording controller tracks Start, Pause, Resume, and Stop states.</summary>
    [Fact]
    public void ScreenRecordingTracksStartPauseResumeStop()
    {
        var recorder = new ScreenRecordingController();
        recorder.Start(new RecordingOptions(IncludeSystemAudio: true, IncludeMicrophone: false));
        Assert.True(recorder.IsRecording);
        Assert.False(recorder.IsPaused);

        recorder.Pause();
        Assert.True(recorder.IsPaused);

        recorder.Resume();
        Assert.False(recorder.IsPaused);

        recorder.Stop();
        Assert.False(recorder.IsRecording);
    }

    /// <summary>Verifies trim range creation validates bounds and computes clip duration.</summary>
    [Fact]
    public void RecordingEditorValidatesTrimRange()
    {
        var range = RecordingEditorController.CreateTrimRange(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(6), range.Duration);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RecordingEditorController.CreateTrimRange(
                TimeSpan.FromSeconds(8),
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(10)));
    }

    /// <summary>Verifies media compression clamps quality percentages into [1, 100].</summary>
    [Fact]
    public void MediaCompressionNormalizesQuality()
    {
        Assert.Equal(1, MediaCompressionController.NormalizeQuality(-5));
        Assert.Equal(100, MediaCompressionController.NormalizeQuality(150));
        Assert.Equal(75, MediaCompressionController.NormalizeQuality(75));
    }
}
