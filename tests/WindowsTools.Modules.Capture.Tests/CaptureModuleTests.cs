using WindowsTools.Modules.Capture.Annotations;
using WindowsTools.Modules.Capture.Camera;
using WindowsTools.Modules.Capture.Media;
using WindowsTools.Modules.Capture.Recording;
using WindowsTools.Modules.Capture.Screenshots;
using WindowsTools.Modules.Capture.VideoEditor;
using Xunit;

namespace WindowsTools.Modules.Capture.Tests;

public sealed class CaptureModuleTests : IDisposable
{
    private readonly string _tempDir;

    public CaptureModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wt-capture-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void DpiCoordinateConverterScalesMixedDpiRectCorrectly()
    {
        var rect = DpiCoordinateConverter.DipToPhysical(100, 50, 200, 100, 144);
        Assert.Equal(new CaptureRect(150, 75, 300, 150), rect);
    }

    [Fact]
    public void AnnotationDocumentSupportsUndoAndRedo()
    {
        var doc = new AnnotationDocument();
        var item = new AnnotationItem(Guid.NewGuid(), AnnotationKind.Arrow, 10, 10, 50, 50);

        doc.Add(item);
        Assert.Single(doc.Items);
        Assert.True(doc.CanUndo);

        Assert.True(doc.Undo());
        Assert.Empty(doc.Items);
        Assert.True(doc.CanRedo);

        Assert.True(doc.Redo());
        Assert.Single(doc.Items);
    }

    [Fact]
    public async Task ScreenRecorderPreservesPartialSegmentOnFailure()
    {
        var recorder = new ScreenRecorderController();
        var partPath = recorder.StartSession(_tempDir);
        await File.WriteAllTextAsync(partPath, "partial-frames");

        var preserved = recorder.CompleteSession(encoderSucceeded: false);
        Assert.Equal(partPath, preserved);
        Assert.True(File.Exists(partPath));
        Assert.Equal(RecordingState.Idle, recorder.State);
    }

    [Fact]
    public void VideoTrimPlanValidatesBounds()
    {
        var valid = new VideoTrimPlan(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(10),
            [(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6))],
            VideoExportFormat.Mp4,
            PreferStreamCopy: true);

        Assert.True(valid.IsValid(TimeSpan.FromSeconds(15)));
        Assert.False(valid.IsValid(TimeSpan.FromSeconds(8)));
    }

    [Fact]
    public void MediaCompressionNeverOverwritesWithoutConfirmation()
    {
        var safePath = MediaCompressionService.ResolveOutputPath(@"C:\media\clip.mp4", overwriteConfirmed: false);
        Assert.Equal(@"C:\media\clip-compressed.mp4", safePath);

        var overwritePath = MediaCompressionService.ResolveOutputPath(@"C:\media\clip.mp4", overwriteConfirmed: true);
        Assert.Equal(@"C:\media\clip.mp4", overwritePath);
    }

    [Fact]
    public void CameraPreviewReleasesDeviceImmediatelyOnClose()
    {
        var lease = new FakeCameraLease();
        using var controller = new CameraPreviewController();

        controller.StartPreview("cam-0", lease);
        Assert.True(controller.IsActive);

        controller.CloseAndRelease();
        Assert.False(controller.IsActive);
        Assert.True(lease.IsDisposed);
    }

    private sealed class FakeCameraLease : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }
}
