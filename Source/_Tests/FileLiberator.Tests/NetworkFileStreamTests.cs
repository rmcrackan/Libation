using AaxDecrypter;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FileLiberator.Tests;

[TestClass]
public class NetworkFileStreamTests
{
	private string root = string.Empty;

	[TestInitialize]
	public void CreateRoot() => root = Directory.CreateTempSubdirectory("NetworkFileStreamTests").FullName;

	[TestCleanup]
	public void DeleteRoot() => Directory.Delete(root, true);

	[TestMethod]
	public async Task download_resumes_past_five_interruptions_when_making_progress()
	{
		// Each response must exceed DATA_FLUSH_SZ (1 MiB) so WritePosition advances before the socket closes.
		const int bytesPerResponse = 1024 * 1024 + 64 * 1024;
		const int totalBytes = 8 * bytesPerResponse;

		using var server = new ChunkedTruncatingServer(totalBytes, bytesPerResponse);
		var savePath = Path.Combine(root, "book.aaxc");

		using var nfs = new NetworkFileStream(savePath, new Uri(server.Url));
		await nfs.BeginDownloadingAsync();
		await nfs.DownloadTask!;

		Assert.IsNull(nfs.DownloadException);
		Assert.AreEqual(totalBytes, nfs.WritePosition);
		CollectionAssert.AreEqual(server.Payload, await File.ReadAllBytesAsync(savePath));
	}

	[TestMethod]
	public async Task download_fails_on_interruption_without_progress()
	{
		const int bytesPerResponse = 1024 * 1024 + 64 * 1024;
		const int totalBytes = 4 * bytesPerResponse;

		using var server = new ChunkedTruncatingServer(totalBytes, maxBytesPerResponse: bytesPerResponse, maxRequestsWithData: 1);
		var savePath = Path.Combine(root, "book.aaxc");

		using var nfs = new NetworkFileStream(savePath, new Uri(server.Url));
		await nfs.BeginDownloadingAsync();
		await nfs.DownloadTask!;

		Assert.IsNotNull(nfs.DownloadException);
		Assert.IsTrue(nfs.WritePosition > 1024 * 1024 && nfs.WritePosition <= bytesPerResponse);
	}

	[TestMethod]
	public async Task download_resumes_past_five_premature_eofs_when_making_progress()
	{
		// Triggers PrematureEofException (ReadAsync returning 0 before Content-Length) 7 times.
		// Prior to removing MAX_EOF_RETRIES = 5, this failed on the 6th premature EOF.
		const int bytesPerResponse = 1024 * 1024 + 64 * 1024;
		const int totalBytes = 8 * bytesPerResponse;
		var payload = new byte[totalBytes];
		new Random(99).NextBytes(payload);

		using var handler = new PrematureEofHandler(payload, bytesPerResponse);
		var savePath = Path.Combine(root, "eof-book.aaxc");

		using var nfs = new NetworkFileStream(savePath, new Uri("http://localhost/eof-book.aaxc"))
		{
			MessageHandler = handler
		};
		await nfs.BeginDownloadingAsync();
		await nfs.DownloadTask!;

		Assert.IsNull(nfs.DownloadException);
		Assert.AreEqual(totalBytes, nfs.WritePosition);
		Assert.AreEqual(8, handler.RequestCount);
		CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(savePath));
	}

	[TestMethod]
	public async Task download_fails_on_premature_eof_without_progress()
	{
		const int bytesPerResponse = 1024 * 1024 + 64 * 1024;
		const int totalBytes = 4 * bytesPerResponse;
		var payload = new byte[totalBytes];
		new Random(100).NextBytes(payload);

		using var handler = new PrematureEofHandler(payload, bytesPerResponse, maxRequestsWithData: 1);
		var savePath = Path.Combine(root, "eof-stall.aaxc");

		using var nfs = new NetworkFileStream(savePath, new Uri("http://localhost/eof-stall.aaxc"))
		{
			MessageHandler = handler
		};
		await nfs.BeginDownloadingAsync();
		await nfs.DownloadTask!;

		Assert.IsNotNull(nfs.DownloadException);
		Assert.AreEqual(5, handler.RequestCount);
		Assert.IsTrue(nfs.WritePosition > 1024 * 1024 && nfs.WritePosition <= bytesPerResponse);
	}

	[TestMethod]
	public async Task download_recovers_from_transient_no_progress_interruptions_and_resets_counter()
	{
		const int bytesPerResponse = 1024 * 1024 + 64 * 1024;
		const int totalBytes = 4 * bytesPerResponse;
		var payload = new byte[totalBytes];
		new Random(101).NextBytes(payload);

		// Requests 2,3 stall (0 bytes), request 4 makes progress (resets counter),
		// requests 5,6 stall again (0 bytes), and remaining requests finish the download.
		using var handler = new PrematureEofHandler(
			payload,
			req => req is 2 or 3 or 5 or 6 ? 0 : bytesPerResponse);
		var savePath = Path.Combine(root, "eof-transient-stall.aaxc");

		using var nfs = new NetworkFileStream(savePath, new Uri("http://localhost/eof-transient-stall.aaxc"))
		{
			MessageHandler = handler
		};
		await nfs.BeginDownloadingAsync();
		await nfs.DownloadTask!;

		Assert.IsNull(nfs.DownloadException);
		Assert.AreEqual(totalBytes, nfs.WritePosition);
		Assert.AreEqual(8, handler.RequestCount);
		CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(savePath));
	}

	private sealed class PrematureEofHandler(byte[] payload, Func<int, int> bytesForRequest) : HttpMessageHandler
	{
		public PrematureEofHandler(byte[] payload, int maxBytesPerResponse, int maxRequestsWithData = int.MaxValue)
			: this(payload, req => req <= maxRequestsWithData ? maxBytesPerResponse : 0) { }

		public int RequestCount { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			RequestCount++;
			var rangeStart = request.Headers.Range?.Ranges is { Count: > 0 } ranges
				? ranges.GetEnumerator() is var e && e.MoveNext() ? e.Current.From ?? 0 : 0
				: 0;

			var remaining = payload.Length - (int)rangeStart;
			var toSend = Math.Min(remaining, bytesForRequest(RequestCount));
			var stream = new TruncatingReadStream(payload, (int)rangeStart, toSend);
			var content = new StreamContent(stream);
			content.Headers.ContentLength = remaining;
			if (rangeStart > 0)
				content.Headers.ContentRange = new ContentRangeHeaderValue(rangeStart, payload.Length - 1, payload.Length);

			var response = new HttpResponseMessage(rangeStart > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
			{
				Content = content
			};
			return Task.FromResult(response);
		}
	}

	private sealed class TruncatingReadStream(byte[] payload, int offset, int maxBytes) : Stream
	{
		private int _pos;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => _pos; set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override int Read(byte[] buffer, int destOffset, int count)
		{
			var n = Math.Min(count, maxBytes - _pos);
			if (n <= 0) return 0;
			Buffer.BlockCopy(payload, offset + _pos, buffer, destOffset, n);
			_pos += n;
			return n;
		}
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>
	/// Minimal HTTP range server that advertises Content-Length/Content-Range for the full
	/// payload (or remaining range) but closes the socket after sending at most
	/// <c>maxBytesPerResponse</c> bytes, triggering <see cref="HttpIOException"/> (<see cref="HttpRequestError.ResponseEnded"/>).
	/// </summary>
	private sealed class ChunkedTruncatingServer : IDisposable
	{
		private readonly TcpListener listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource stop = new();
		private readonly int maxBytesPerResponse;
		private readonly int maxRequestsWithData;
		private int requestCount;

		public byte[] Payload { get; }
		public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/book.aaxc";

		public ChunkedTruncatingServer(int totalBytes, int maxBytesPerResponse, int maxRequestsWithData = int.MaxValue)
		{
			this.maxBytesPerResponse = maxBytesPerResponse;
			this.maxRequestsWithData = maxRequestsWithData;
			Payload = new byte[totalBytes];
			new Random(42).NextBytes(Payload);
			listener.Start();
			_ = Task.Run(ServeAsync);
		}

		private async Task ServeAsync()
		{
			while (!stop.IsCancellationRequested)
			{
				TcpClient client;
				try { client = await listener.AcceptTcpClientAsync(stop.Token); }
				catch { break; }

				_ = Task.Run(() => HandleClientAsync(client));
			}
		}

		private async Task HandleClientAsync(TcpClient client)
		{
			using (client)
			await using (var stream = client.GetStream())
			{
				var buf = new byte[4096];
				var read = await stream.ReadAsync(buf, stop.Token);
				var req = Encoding.ASCII.GetString(buf, 0, read);

				long rangeStart = 0;
				var match = Regex.Match(req, @"Range:\s*bytes=(\d+)-", RegexOptions.IgnoreCase);
				if (match.Success)
					rangeStart = long.Parse(match.Groups[1].Value);

				var remaining = Payload.Length - (int)rangeStart;
				var reqNum = Interlocked.Increment(ref requestCount);
				var toSend = reqNum <= maxRequestsWithData ? Math.Min(remaining, maxBytesPerResponse) : 0;

				var headers = rangeStart > 0
					? $"HTTP/1.1 206 Partial Content\r\nContent-Length: {remaining}\r\nContent-Range: bytes {rangeStart}-{Payload.Length - 1}/{Payload.Length}\r\nConnection: close\r\n\r\n"
					: $"HTTP/1.1 200 OK\r\nContent-Length: {Payload.Length}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";

				await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), stop.Token);
				if (toSend > 0)
					await stream.WriteAsync(Payload.AsMemory((int)rangeStart, toSend), stop.Token);
				await stream.FlushAsync(stop.Token);
			}
		}

		public void Dispose()
		{
			stop.Cancel();
			listener.Stop();
			stop.Dispose();
		}
	}
}
