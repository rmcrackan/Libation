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
		private readonly byte[] payload;
		private readonly string? eTag;

		public System.Collections.Generic.List<long> RequestedStartOffsets { get; } = new();
		public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/book.aaxc";

		public RangeTestServer(byte[] payload, string? eTag)
		{
			this.payload = payload;
			this.eTag = eTag;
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
				lock (RequestedStartOffsets)
					RequestedStartOffsets.Add(start);

				int len = payload.Length - (int)start;
				var sb = new StringBuilder();
				sb.Append("HTTP/1.1 206 Partial Content\r\n");
				sb.Append($"Content-Range: bytes {start}-{payload.Length - 1}/{payload.Length}\r\n");
				sb.Append($"Content-Length: {len}\r\n");
				if (eTag is not null)
					sb.Append($"ETag: {eTag}\r\n");
				sb.Append("Connection: close\r\n\r\n");

				var headers = Encoding.ASCII.GetBytes(sb.ToString());
				await stream.WriteAsync(headers, stop.Token);
				await stream.WriteAsync(payload.AsMemory((int)start, len), stop.Token);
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
