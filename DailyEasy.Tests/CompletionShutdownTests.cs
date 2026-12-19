using Xunit;

namespace DailyEasy.Tests;

public class CompletionShutdownTests
{
    [Fact]
    public void OnlyCompleteSuccessfulSelectionsQualify()
    {
        var now = DateTimeOffset.Now;
        Game[] pair = [Game.Zenless, Game.Genshin];
        var batch = new Batch(now, pair.Select(g => new RunItem(g, "", now, now, new(Outcome.Success, ""))).ToList());
        Assert.True(CompletionShutdown.Eligible(batch, pair));
        Assert.False(CompletionShutdown.Eligible(batch with { Stopped = true }, pair));
        Assert.False(CompletionShutdown.Eligible(batch, Enum.GetValues<Game>()));
        Assert.False(CompletionShutdown.Eligible(new(now, []), []));
        foreach (var outcome in Enum.GetValues<Outcome>().Where(o => o != Outcome.Success))
        {
            batch.Items[1] = batch.Items[1] with { Result = new(outcome, "") };
            Assert.False(CompletionShutdown.Eligible(batch, pair));
        }
    }

    [Fact]
    public async Task CountdownCanBeCancelledAtLastTickAndRechecksConflicts()
    {
        int calls = 0;
        Task FakeRequest() { calls++; return Task.CompletedTask; }
        using var cancel = new CancellationTokenSource();
        var seconds = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CompletionShutdown.Run(seconds.Add, () =>
            {
                if (seconds.Count == 60) cancel.Cancel();
                return Task.CompletedTask;
            }, () => null, FakeRequest, cancel.Token));
        Assert.Equal(Enumerable.Range(1, 60).Reverse(), seconds);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CompletionShutdown.Run(_ => { }, () => Task.CompletedTask, () => "客户端仍在运行", FakeRequest, default));
        Assert.Equal(0, calls);
        await CompletionShutdown.Run(_ => { }, () => Task.CompletedTask, () => null, FakeRequest, default);
        Assert.Equal(1, calls);
    }
}
