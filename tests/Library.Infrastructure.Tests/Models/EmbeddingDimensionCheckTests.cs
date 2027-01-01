using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Models;

public sealed class EmbeddingDimensionCheckTests
{
    [Fact]
    public async Task Passes_when_dimensions_match()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions()),
            new Lifetime(),
            TimeProvider.System,
            NullLogger<EmbeddingDimensionCheck>.Instance);

        await Should.NotThrowAsync(() => check.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Fails_start_up_when_dimensions_differ()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(768),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions()),
            new Lifetime(),
            TimeProvider.System,
            NullLogger<EmbeddingDimensionCheck>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        ex.Message.ShouldContain("768");
        ex.Message.ShouldContain("1024");
    }

    [Fact]
    public async Task Fails_start_up_when_chunks_can_exceed_the_model_input_window()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: 512),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 1000 }),
            new Lifetime(),
            TimeProvider.System,
            NullLogger<EmbeddingDimensionCheck>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        ex.Message.ShouldContain("Chunking:MaxTokens is 1000");
        ex.Message.ShouldContain("512");
    }

    [Fact]
    public async Task Accepts_a_window_at_least_as_long_as_the_largest_chunk_and_a_server_that_does_not_report_one()
    {
        await Should.NotThrowAsync(() => new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: 1000),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 1000 }),
            new Lifetime(),
            TimeProvider.System,
            NullLogger<EmbeddingDimensionCheck>.Instance).StartAsync(CancellationToken.None));

        await Should.NotThrowAsync(() => new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: null),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 8000 }),
            new Lifetime(),
            TimeProvider.System,
            NullLogger<EmbeddingDimensionCheck>.Instance).StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task An_embedding_server_that_is_away_does_not_stop_start_up_and_the_model_is_checked_when_it_answers()
    {
        var client = new FixedDimensionClient(1024) { Away = 2 };
        var lifetime = new Lifetime();
        using var check = Check(client, lifetime);

        await Should.NotThrowAsync(() => check.StartAsync(CancellationToken.None));
        await client.Answered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        client.Calls.ShouldBe(3);
        await check.StopAsync(CancellationToken.None);
        lifetime.Stopped.Task.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task A_model_that_does_not_fit_stops_the_host_when_the_server_it_waited_for_answers()
    {
        var lifetime = new Lifetime();
        using var check = Check(new FixedDimensionClient(768) { Away = 1 }, lifetime);
        try
        {
            await check.StartAsync(CancellationToken.None);
            await lifetime.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(30));

            Environment.ExitCode.ShouldBe(1);
        }
        finally
        {
            Environment.ExitCode = 0;
        }
    }

    [Fact]
    public async Task A_server_that_answers_with_an_error_is_asked_again_and_does_not_stop_the_host()
    {
        var client = new FixedDimensionClient(1024) { Away = 1, Errors = 3 };
        var lifetime = new Lifetime();
        using var check = Check(client, lifetime);
        try
        {
            await check.StartAsync(CancellationToken.None);
            await client.Answered.Task.WaitAsync(TimeSpan.FromSeconds(30));

            client.Calls.ShouldBe(5);
            await check.StopAsync(CancellationToken.None);
            lifetime.Stopped.Task.IsCompleted.ShouldBeFalse();
            Environment.ExitCode.ShouldBe(0);
        }
        finally
        {
            Environment.ExitCode = 0;
        }
    }

    [Fact]
    public async Task Stopping_the_host_ends_the_wait_for_the_embedding_server()
    {
        var client = new FixedDimensionClient(1024) { Away = int.MaxValue };
        var lifetime = new Lifetime();
        using var check = Check(client, lifetime);
        await check.StartAsync(CancellationToken.None);

        await check.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        var calls = client.Calls;
        await Task.Delay(100);
        client.Calls.ShouldBe(calls);
        lifetime.Stopped.Task.IsCompleted.ShouldBeFalse();
    }

    private static EmbeddingDimensionCheck Check(IEmbeddingClient client, Lifetime lifetime) => new(
        client,
        Options.Create(new ModelsOptions()),
        Options.Create(new ChunkingOptions()),
        lifetime,
        new ShortWaits(),
        NullLogger<EmbeddingDimensionCheck>.Instance);

    /// <summary>Every wait is over in a moment, so the seconds between two tries do not slow the tests.</summary>
    private sealed class ShortWaits : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.FromMilliseconds(10), period);
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => Stopped.TrySetResult();
    }

    private sealed class FixedDimensionClient(int dimensions, int? maxInputLength = null) : IEmbeddingClient, IEmbeddingModelInfo
    {
        /// <summary>The number of requests that find no server before one answers.</summary>
        public int Away { get; init; }

        /// <summary>After those, the number of requests the server answers with an error of its own.</summary>
        public int Errors { get; init; }

        public int Calls { get; private set; }

        public TaskCompletionSource Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            if (++Calls <= Away)
            {
                return Task.FromException<IReadOnlyList<ReadOnlyMemory<float>>>(new ServiceUnavailableException(ServiceOutage.ModelServer, new HttpRequestException("connection refused")));
            }

            if (Calls <= Away + Errors)
            {
                return Task.FromException<IReadOnlyList<ReadOnlyMemory<float>>>(new HttpRequestException("model is loading", null, System.Net.HttpStatusCode.InternalServerError));
            }

            Answered.TrySetResult();
            return Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(_ => new ReadOnlyMemory<float>(new float[dimensions])).ToList());
        }

        public Task<int?> GetMaxInputLengthAsync(CancellationToken cancellationToken) => Task.FromResult(maxInputLength);
    }
}
