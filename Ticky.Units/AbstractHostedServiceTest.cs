using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ticky.Internal.Services.Hosted;
using BaseConstants = Ticky.Base.Constants;

namespace Ticky.Units;

/// <summary>How the timer behind every hosted job runs it.</summary>
public class AbstractHostedServiceTest
{
    /// <summary>Notes when the job warns that it skipped a run.</summary>
    private class SkipLogger : ILogger<SlowJob>
    {
        public readonly TaskCompletionSource Skipped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Skipped.TrySetResult();
        }
    }

    /// <summary>A job whose first run waits until the test lets it finish.</summary>
    private class SlowJob : AbstractHostedService<SlowJob>
    {
        public SlowJob(IServiceScopeFactory serviceScopeFactory) : base(
            serviceScopeFactory,
            TimeSpan.FromSeconds(BaseConstants.Limits.MINIMUM_SECOND_HOSTED_SERVICE_DELAY),
            TimeSpan.FromHours(1))
        {
            Logger = SkipLog;
        }

        public readonly SkipLogger SkipLog = new();
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly SemaphoreSlim RunStarted = new(0);
        public int Started;
        public int MostAtOnce;
        private int _running;

        public void RunEvery(TimeSpan interval) => ChangeTimer(TimeSpan.Zero, interval);

        protected override async Task OnRun()
        {
            Interlocked.Increment(ref Started);
            var running = Interlocked.Increment(ref _running);
            InterlockedMax(ref MostAtOnce, running);
            RunStarted.Release();

            await Release.Task;

            Interlocked.Decrement(ref _running);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while ((current = target) < value && Interlocked.CompareExchange(ref target, value, current) != current) { }
        }
    }

    [Test]
    public async Task Job_StillRunningWhenTheTimerFiresAgain_IsNotStartedASecondTime()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        var job = new SlowJob(provider.GetRequiredService<IServiceScopeFactory>());

        try
        {
            job.RunEvery(TimeSpan.FromMilliseconds(20));
            Assert.That(await job.RunStarted.WaitAsync(TimeSpan.FromSeconds(5)), Is.True, "The first run never started.");

            // A tick comes while the first run is still going, and is skipped.
            Assert.That(await Task.WhenAny(job.SkipLog.Skipped.Task, Task.Delay(TimeSpan.FromSeconds(5))),
                Is.SameAs(job.SkipLog.Skipped.Task), "No tick came while the first run was going.");
            Assert.That(job.Started, Is.EqualTo(1));

            // Once it finishes, a later tick runs the job again.
            job.Release.SetResult();
            Assert.That(await job.RunStarted.WaitAsync(TimeSpan.FromSeconds(5)), Is.True, "The job never ran again.");
            Assert.That(job.MostAtOnce, Is.EqualTo(1));
        }
        finally
        {
            job.Dispose();
        }
    }
}
