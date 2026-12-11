using AaxDecrypter;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FileLiberator.Tests;

[TestClass]
public class NetworkFileStreamResumeMismatchTests
{
	[TestMethod]
	public async Task BeginDownloadingAsync_resets_partial_when_content_length_changes()
	{
		var oldPayload = MakePayload(1024, seed: 1);
		var newPayload = MakePayload(2048, seed: 2);
		using var server = new RangeTestServer(newPayload, eTag: "\"new-etag\"");
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var partialLen = 512;
		await File.WriteAllBytesAsync(filePath, oldPayload[..partialLen]);

		var nfs = DeserializePartial(filePath, server.Url, writePosition: partialLen, contentLength: oldPayload.Length, eTag: "\"old-etag\"");
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsNull(nfs.DownloadException);
			Assert.AreEqual(newPayload.Length, nfs.ContentLength);
			Assert.AreEqual(newPayload.Length, nfs.WritePosition);
			Assert.AreEqual("\"new-etag\"", nfs.ETag);
		}

		CollectionAssert.AreEqual(newPayload, await File.ReadAllBytesAsync(filePath));
		Assert.AreEqual(0, server.RequestedStartOffsets[^1], "Should restart from byte 0 after content-length mismatch.");
	}

	[TestMethod]
	public async Task BeginDownloadingAsync_resets_partial_when_etag_changes_with_same_length()
	{
		var oldPayload = MakePayload(1024, seed: 3);
		var newPayload = MakePayload(1024, seed: 4);
		using var server = new RangeTestServer(newPayload, eTag: "\"new-etag\"");
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var partialLen = 512;
		await File.WriteAllBytesAsync(filePath, oldPayload[..partialLen]);

		var nfs = DeserializePartial(filePath, server.Url, writePosition: partialLen, contentLength: oldPayload.Length, eTag: "\"old-etag\"");
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsNull(nfs.DownloadException);
			Assert.AreEqual(newPayload.Length, nfs.ContentLength);
			Assert.AreEqual("\"new-etag\"", nfs.ETag);
		}

		CollectionAssert.AreEqual(newPayload, await File.ReadAllBytesAsync(filePath));
		Assert.AreEqual(0, server.RequestedStartOffsets[^1], "Should restart from byte 0 after ETag mismatch.");
	}

	[TestMethod]
	public async Task BeginDownloadingAsync_resumes_when_etag_missing_and_content_length_matches()
	{
		var payload = MakePayload(1024, seed: 5);
		using var server = new RangeTestServer(payload, eTag: "\"server-etag\"");
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var partialLen = 512;
		await File.WriteAllBytesAsync(filePath, payload[..partialLen]);

		// Simulate an older .json file without an ETag property
		var nfs = DeserializePartial(filePath, server.Url, writePosition: partialLen, contentLength: payload.Length, eTag: null);
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsNull(nfs.DownloadException);
			Assert.AreEqual(payload.Length, nfs.WritePosition);
			Assert.AreEqual("\"server-etag\"", nfs.ETag);
		}

		CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(filePath));
		CollectionAssert.AreEqual(new long[] { partialLen }, server.RequestedStartOffsets);
	}

	[TestMethod]
	public async Task BeginDownloadingAsync_resumes_when_etag_and_content_length_match()
	{
		var payload = MakePayload(1024, seed: 6);
		using var server = new RangeTestServer(payload, eTag: "\"same-etag\"");
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var partialLen = 512;
		await File.WriteAllBytesAsync(filePath, payload[..partialLen]);

		var nfs = DeserializePartial(filePath, server.Url, writePosition: partialLen, contentLength: payload.Length, eTag: "\"same-etag\"");
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsNull(nfs.DownloadException);
			Assert.AreEqual(payload.Length, nfs.WritePosition);
			Assert.AreEqual("\"same-etag\"", nfs.ETag);
		}

		CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(filePath));
		CollectionAssert.AreEqual(new long[] { partialLen }, server.RequestedStartOffsets);
	}

	[TestMethod]
	public async Task BeginDownloadingAsync_resets_partial_when_server_returns_416()
	{
		var oldPayload = MakePayload(2048, seed: 7);
		var newPayload = MakePayload(512, seed: 8);
		using var server = new RangeTestServer(newPayload, eTag: "\"shrunk-etag\"");
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var partialLen = 1024;
		await File.WriteAllBytesAsync(filePath, oldPayload[..partialLen]);

		// WritePosition <= recorded ContentLength, but > server's new file size -> server returns 416.
		var nfs = DeserializePartial(filePath, server.Url, writePosition: partialLen, contentLength: oldPayload.Length, eTag: "\"old-etag\"");
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsNull(nfs.DownloadException);
			Assert.AreEqual(newPayload.Length, nfs.ContentLength);
			Assert.AreEqual(newPayload.Length, nfs.WritePosition);
			Assert.AreEqual("\"shrunk-etag\"", nfs.ETag);
		}

		CollectionAssert.AreEqual(newPayload, await File.ReadAllBytesAsync(filePath));
		CollectionAssert.AreEqual(new long[] { partialLen, 0 }, server.RequestedStartOffsets);
	}

	[TestMethod]
	public async Task DownloadLoop_fails_when_reconnect_etag_changes()
	{
		var payload = MakePayload(1024, seed: 9);
		var requestCount = 0;
		using var server = new RangeTestServer((reqNum, start) =>
		{
			requestCount = reqNum;
			return reqNum == 1
				? (payload, "\"etag-1\"", 512)
				: (payload, "\"etag-2\"", null);
		});
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var nfs = new NetworkFileStream(filePath, new Uri(server.Url), 0);
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsInstanceOfType<WebException>(nfs.DownloadException);
			Assert.AreEqual(512, nfs.WritePosition);
			Assert.AreEqual(2, requestCount);
		}
	}

	[TestMethod]
	public async Task DownloadLoop_fails_when_reconnect_content_length_changes()
	{
		var payload1 = MakePayload(1024, seed: 10);
		var payload2 = MakePayload(2048, seed: 11);
		using var server = new RangeTestServer((reqNum, start) => reqNum == 1
			? (payload1, null, 512)
			: (payload2, null, null));
		using var dir = new TempDir();

		var filePath = Path.Combine(dir.Path, "book.aaxc");
		var nfs = new NetworkFileStream(filePath, new Uri(server.Url), 0);
		await using (nfs)
		{
			await nfs.BeginDownloadingAsync();
			await nfs.DownloadTask!;

			Assert.IsInstanceOfType<WebException>(nfs.DownloadException);
			Assert.AreEqual(512, nfs.WritePosition);
		}
	}

	private static byte[] MakePayload(int length, int seed)
	{
		var data = new byte[length];
		new Random(seed).NextBytes(data);
		return data;
	}

	private static NetworkFileStream DeserializePartial(string filePath, string url, long writePosition, long contentLength, string? eTag)
	{
		var json = JsonConvert.SerializeObject(new
		{
			SaveFilePath = filePath,
			Uri = url,
			RequestHeaders = new System.Collections.Generic.Dictionary<string, string>(),
			WritePosition = writePosition,
			ContentLength = contentLength,
			ETag = eTag
		});
		return JsonConvert.DeserializeObject<NetworkFileStream>(json)
			?? throw new InvalidOperationException("Failed to deserialize NetworkFileStream");
	}

	private sealed class TempDir : IDisposable
	{
		public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nfs-test-{Guid.NewGuid():N}");
		public TempDir() => Directory.CreateDirectory(Path);
		public void Dispose()
		{
			try { Directory.Delete(Path, recursive: true); } catch { }
		}
	}

	private sealed class RangeTestServer : IDisposable
	{
		private readonly TcpListener listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource stop = new();
		private readonly Func<int, long, (byte[] Payload, string? ETag, int? MaxBodyBytes)> responseFactory;
		private int requestCounter;

		public System.Collections.Generic.List<long> RequestedStartOffsets { get; } = new();
		public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/book.aaxc";

		public RangeTestServer(byte[] payload, string? eTag)
			: this((_, _) => (payload, eTag, null))
		{
		}

		public RangeTestServer(Func<int, long, (byte[] Payload, string? ETag, int? MaxBodyBytes)> responseFactory)
		{
			this.responseFactory = responseFactory;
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
				int n = await stream.ReadAsync(buf, stop.Token);
				var req = Encoding.ASCII.GetString(buf, 0, n);
				long start = 0;
				foreach (var line in req.Split("\r\n"))
				{
					if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
					{
						var dash = line.IndexOf('-', "Range: bytes=".Length);
						if (dash > 0 && long.TryParse(line["Range: bytes=".Length..dash], out var s))
							start = s;
					}
				}
				int reqNum;
				lock (RequestedStartOffsets)
				{
					RequestedStartOffsets.Add(start);
					reqNum = ++requestCounter;
				}

				var (payload, eTag, maxBodyBytes) = responseFactory(reqNum, start);
				if (start >= payload.Length)
				{
					var errHeaders = Encoding.ASCII.GetBytes(
						$"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{payload.Length}\r\nConnection: close\r\n\r\n");
					await stream.WriteAsync(errHeaders, stop.Token);
					await stream.FlushAsync(stop.Token);
					return;
				}

				int len = payload.Length - (int)start;
				int bytesToSend = maxBodyBytes.HasValue ? Math.Min(len, maxBodyBytes.Value) : len;
				long end = start + bytesToSend - 1;
				var sb = new StringBuilder();
				sb.Append("HTTP/1.1 206 Partial Content\r\n");
				sb.Append($"Content-Range: bytes {start}-{end}/{payload.Length}\r\n");
				sb.Append($"Content-Length: {bytesToSend}\r\n");
				if (eTag is not null)
					sb.Append($"ETag: {eTag}\r\n");
				sb.Append("Connection: close\r\n\r\n");

				var headers = Encoding.ASCII.GetBytes(sb.ToString());
				await stream.WriteAsync(headers, stop.Token);
				await stream.WriteAsync(payload.AsMemory((int)start, bytesToSend), stop.Token);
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
