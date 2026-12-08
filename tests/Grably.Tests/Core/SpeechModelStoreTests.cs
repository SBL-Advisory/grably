using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Grably.Core.Speech;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.Core;

public sealed class SpeechModelStoreTests : IDisposable
{
    private static readonly byte[] Payload = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static SpeechModel Model(byte[]? expected = null) => new(
        SpeechModelSize.Standard, "test-model.bin", new Uri("https://models.example/test-model.bin"),
        Payload.Length, Convert.ToHexStringLower(SHA256.HashData(expected ?? Payload)));

    private SpeechModelStore Store(RangeServer server) => new(_folder, new HttpClient(server), NullLogger.Instance);

    [Fact]
    public async Task A_model_is_downloaded_checked_and_kept_under_its_name()
    {
        var server = new RangeServer();
        var store = Store(server);
        var model = Model();
        var reports = new List<double>();

        var path = await store.EnsureAsync(model, new SyncProgress(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.True(store.IsInstalled(model));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(1, reports[^1]);
        Assert.Equal(reports.Order(), reports);

        await store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, server.Requests); // there already: not downloaded again
    }

    [Fact]
    public async Task An_unfinished_download_goes_on_from_where_it_stopped()
    {
        var server = new RangeServer();
        var store = Store(server);
        var model = Model();
        Directory.CreateDirectory(_folder);
        await File.WriteAllBytesAsync(store.PathOf(model) + ".part", Payload[..120_000], TestContext.Current.CancellationToken);
        Assert.Equal(120_000, store.BytesOnDisk(model));

        await store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(120_000, server.LastRangeFrom);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(store.PathOf(model), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_server_that_sends_the_whole_file_again_starts_the_download_afresh()
    {
        var server = new RangeServer { IgnoreRange = true };
        var store = Store(server);
        var model = Model();
        Directory.CreateDirectory(_folder);
        await File.WriteAllBytesAsync(store.PathOf(model) + ".part", Payload[..50_000], TestContext.Current.CancellationToken);

        await store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Payload, await File.ReadAllBytesAsync(store.PathOf(model), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_download_that_is_not_the_pinned_file_is_refused_and_deleted()
    {
        var store = Store(new RangeServer());
        var model = Model(expected: [1, 2, 3]);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(store.IsInstalled(model));
        Assert.Equal(0, store.BytesOnDisk(model));
    }

    [Fact]
    public async Task A_cancelled_download_keeps_what_it_has_and_remove_deletes_everything()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var server = new RangeServer { OnChunk = sent => { if (sent >= 100_000) { cancel.Cancel(); } } };
        var store = Store(server);
        var model = Model();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.EnsureAsync(model, cancellationToken: cancel.Token));

        Assert.False(store.IsInstalled(model));
        Assert.InRange(store.BytesOnDisk(model), 1, Payload.Length - 1);
        store.Remove(model);
        Assert.Equal(0, store.BytesOnDisk(model));
    }

    [Fact]
    public async Task A_download_that_ends_early_keeps_what_came_for_the_next_try()
    {
        var store = Store(new RangeServer { Body = Payload[..200_000] });
        var model = Model();

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(store.IsInstalled(model));
        Assert.Equal(200_000, store.BytesOnDisk(model));
    }

    [Fact]
    public async Task A_server_that_sends_more_than_the_pinned_size_is_refused()
    {
        var store = Store(new RangeServer { Body = [.. Payload, .. new byte[50_000]] });
        var model = Model();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(store.IsInstalled(model));
        Assert.Equal(0, store.BytesOnDisk(model));
    }

    [Fact]
    public async Task A_finished_part_that_the_server_has_no_more_of_is_checked_by_its_hash()
    {
        var server = new RangeServer { NothingAfterEnd = true };
        var store = Store(server);
        var model = Model();
        Directory.CreateDirectory(_folder);
        var spoiled = Payload.ToArray();
        spoiled[10] ^= 0xFF;
        await File.WriteAllBytesAsync(store.PathOf(model) + ".part", spoiled, TestContext.Current.CancellationToken);

        // A complete .part is not downloaded again: the hash refuses it and it is deleted, so the next try starts afresh.
        await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, server.Requests);
        Assert.Equal(0, store.BytesOnDisk(model));

        await store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(store.IsInstalled(model));
    }

    [Fact]
    public async Task A_server_that_says_the_range_is_past_the_end_leaves_the_rest_to_the_hash()
    {
        var server = new RangeServer { NothingAfterEnd = true, Body = Payload[..250_000] };
        var store = Store(server);
        var model = Model();
        Directory.CreateDirectory(_folder);
        await File.WriteAllBytesAsync(store.PathOf(model) + ".part", Payload[..260_000], TestContext.Current.CancellationToken);

        // 416 with less than the pinned size: the file is not finished, so it is kept and the download reported as failed.
        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureAsync(model, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(260_000, store.BytesOnDisk(model));
    }

    [Fact]
    public void The_offered_models_are_pinned_to_one_commit_with_a_hash()
    {
        foreach (var model in new[] { SpeechModel.Standard, SpeechModel.Better })
        {
            Assert.Equal("https", model.Url.Scheme);
            Assert.Contains("/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/", model.Url.AbsolutePath, StringComparison.Ordinal);
            Assert.Matches("^[0-9a-f]{64}$", model.Sha256);
            Assert.True(model.Bytes > 50_000_000);
        }

        Assert.Same(SpeechModel.Better, SpeechModel.For(SpeechModelSize.Better));
        Assert.Equal("82 MB", SpeechModel.Standard.SizeText);
    }

    /// <summary>Serves <see cref="Payload"/> in chunks, honouring a Range header unless told not to.</summary>
    private sealed class RangeServer : HttpMessageHandler
    {
        public bool IgnoreRange { get; init; }

        /// <summary>Answers 416 to a range that starts at or after the end of <see cref="Body"/>.</summary>
        public bool NothingAfterEnd { get; init; }

        public byte[] Body { get; init; } = Payload;

        public Action<long>? OnChunk { get; init; }

        public int Requests { get; private set; }

        public long? LastRangeFrom { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var from = request.Headers.Range?.Ranges.First().From ?? 0;
            LastRangeFrom = request.Headers.Range is null ? null : from;
            if (IgnoreRange)
            {
                from = 0;
            }

            if (NothingAfterEnd && from >= Body.Length)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            }

            var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(new ChunkStream(Body, (int)from, OnChunk)),
            };
            if (from > 0)
            {
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, Body.Length - 1, Body.Length);
            }

            return Task.FromResult(response);
        }
    }

    /// <summary>Reads at most 10 KB at a time, so a download takes many reads.</summary>
    private sealed class ChunkStream(byte[] data, int start, Action<long>? onChunk) : MemoryStream(data, start, data.Length - start)
    {
        private long _sent;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, Math.Min(count, 10_000));
            _sent += read;
            onChunk?.Invoke(_sent);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = new byte[Math.Min(buffer.Length, 10_000)];
            var read = Read(chunk, 0, chunk.Length);
            chunk.AsSpan(0, read).CopyTo(buffer.Span);
            return ValueTask.FromResult(read);
        }
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
