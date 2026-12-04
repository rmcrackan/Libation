using AaxDecrypter;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Net;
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

	/// <summary>
	/// Minimal HTTP range server that advertises Content-Length/Content-Range for the full
	/// payload (or remaining range) but closes the socket after sending at most
	/// <c>maxBytesPerResponse</c> bytes, triggering <see cref="PrematureEofException"/>.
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
