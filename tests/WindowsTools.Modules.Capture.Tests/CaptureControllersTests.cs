using WindowsTools.Modules.Capture.Annotations;
using WindowsTools.Modules.Capture.Media;
using WindowsTools.Modules.Capture.Recording;

namespace WindowsTools.Modules.Capture.Tests;

public sealed class CaptureControllersTests
{
    [Fact]
    public void AnnotationEditor_UndoAndRedo_WorksCorrectly()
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

    [Fact]
    public void ScreenRecording_TracksStartPauseResumeStop()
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

    [Fact]
    public void RecordingEditor_ValidatesTrimRange()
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

    [Fact]
    public void MediaCompression_NormalizesQuality()
    {
        Assert.Equal(1, MediaCompressionController.NormalizeQuality(-5));
        Assert.Equal(100, MediaCompressionController.NormalizeQuality(150));
        Assert.Equal(75, MediaCompressionController.NormalizeQuality(75));
    }
}
