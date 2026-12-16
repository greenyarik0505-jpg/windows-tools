using WindowsTools.Modules.Display.Brightness;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class LatestValueSenderTests
{
    [Fact]
    public async Task ValuesPostedDuringASendCollapseToTheLatestAsync()
    {
        var sent = new List<int>();
        var firstSendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var sender = new LatestValueSender(async value =>
        {
            lock (sent)
            {
                sent.Add(value);
            }

            if (value == 10)
            {
                firstSendStarted.SetResult();
                await releaseFirstSend.Task;
            }
        });

        sender.Post(10);
        await firstSendStarted.Task;
        sender.Post(20);
        sender.Post(30);
        sender.Post(40);
        releaseFirstSend.SetResult();
        await sender.Idle;

        Assert.Equal([10, 40], sent);
    }

    [Fact]
    public async Task FailedSendDoesNotStopLaterValuesAsync()
    {
        var sent = new List<int>();
        var sender = new LatestValueSender(value =>
        {
            sent.Add(value);
            return value == 1 ? Task.FromException(new InvalidOperationException("monitor said no")) : Task.CompletedTask;
        });

        sender.Post(1);
        await sender.Idle;
        sender.Post(2);
        await sender.Idle;

        Assert.Equal([1, 2], sent);
    }
}
