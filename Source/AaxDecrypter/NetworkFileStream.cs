using Dinah.Core;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AaxDecrypter;

/// <summary>A resumable, simultaneous file downloader and reader. </summary>
public class NetworkFileStream : Stream, IUpdatable
{
	public event EventHandler? Updated;

	#region Public Properties

	/// <summary> Location to save the downloaded data. </summary>
	[JsonProperty(Required = Required.Always)]
	public string SaveFilePath { get; }

	/// <summary> Http(s) address of the file to download. </summary>
	[JsonProperty(Required = Required.Always)]
	public Uri Uri { get; private set; }

	/// <summary> Http headers to be sent to the server with the request. </summary>
	[JsonProperty(Required = Required.Always)]
	public Dictionary<string, string> RequestHeaders { get; private set; }

	/// <summary> The position in <see cref="SaveFilePath"/> that has been written and flushed to disk. </summary>
	[JsonProperty(Required = Required.Always)]
	public long WritePosition { get; private set; }

	/// <summary> The total length of the <see cref="Uri"/> file to download. </summary>
	[JsonProperty(Required = Required.Always)]
	public long ContentLength { get; private set; }

	/// <summary> Strong ETag of the <see cref="Uri"/> resource, when provided by the server. </summary>
	[JsonProperty]
	public string? ETag { get; private set; }

	[JsonIgnore]
	public bool IsCancelled => _cancellationSource.IsCancellationRequested;

	[JsonIgnore]
	public Task? DownloadTask { get; private set; }

	/// <summary> The exception that ended <see cref="DownloadTask"/> early, or null. </summary>
	[JsonIgnore]
	public Exception? DownloadException { get; private set; }

	private long _speedLimit = 0;
	/// <summary>bytes per second</summary>
	public long SpeedLimit { get => _speedLimit; set => _speedLimit = value <= 0 ? 0 : Math.Max(value, MIN_BYTES_PER_SECOND); }

	#endregion

	#region Private Properties
	private FileStream _writeFile { get; }
	private FileStream _readFile { get; }
	private CancellationTokenSource _cancellationSource { get; } = new();
	private EventWaitHandle? _downloadedPiece { get; set; }

	private DateTime NextUpdateTime { get; set; }

	#endregion

	#region Constants

	//Download memory buffer size
	private const int DOWNLOAD_BUFF_SZ = 8 * 1024;

	//NetworkFileStream will flush all data in _writeFile to disk after every
	//DATA_FLUSH_SZ bytes are written to the file stream.
	private const int DATA_FLUSH_SZ = 1024 * 1024;

	//Number of times per second the download rate is checked and throttled
	private const int THROTTLE_FREQUENCY = 8;

	//Minimum throttle rate. The minimum amount of data that can be throttled
	//on each iteration of the download loop is DOWNLOAD_BUFF_SZ.
	public const int MIN_BYTES_PER_SECOND = DOWNLOAD_BUFF_SZ * THROTTLE_FREQUENCY;

	#endregion

	#region Constructor

	/// <summary> A resumable, simultaneous file downloader and reader. </summary>
	/// <param name="saveFilePath">Path to a location on disk to save the downloaded data from <paramref name="uri"/></param>
	/// <param name="uri">Http(s) address of the file to download.</param>
	/// <param name="writePosition">The position in <paramref name="uri"/> to begin downloading.</param>
	/// <param name="requestHeaders">Http headers to be sent to the server with the <see cref="HttpWebRequest"/>.</param>
	public NetworkFileStream(string saveFilePath, Uri uri, long writePosition = 0, Dictionary<string, string>? requestHeaders = null)
	{
		SaveFilePath = ArgumentValidator.EnsureNotNullOrWhiteSpace(saveFilePath, nameof(saveFilePath));
		Uri = ArgumentValidator.EnsureNotNull(uri, nameof(uri));
		WritePosition = ArgumentValidator.EnsureGreaterThan(writePosition, nameof(writePosition), -1);

		if (!Directory.Exists(Path.GetDirectoryName(saveFilePath)))
			throw new ArgumentException($"Specified {nameof(saveFilePath)} directory \"{Path.GetDirectoryName(saveFilePath)}\" does not exist.");

		RequestHeaders = requestHeaders ?? new();

		_writeFile = new FileStream(SaveFilePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite)
		{
			Position = WritePosition
		};

		if (_writeFile.Length < WritePosition)
		{
			_writeFile.Dispose();
			throw new InvalidDataException($"{SaveFilePath} file length is shorter than {WritePosition}");
		}

		_readFile = new FileStream(SaveFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

		SetUriForSameFile(uri);
	}

	#endregion

	#region Downloader

	/// <summary> Update the <see cref="Dinah.Core.IO.JsonFilePersister{T}"/>. </summary>
	private void OnUpdate(bool waitForWrite = false)
	{
		try
		{
			if (waitForWrite || DateTime.UtcNow > NextUpdateTime)
			{
				Updated?.Invoke(this, EventArgs.Empty);
				//JsonFilePersister Will not allow update intervals shorter than 100 milliseconds
				//If an update is called less than 100 ms since the last update, persister will
				//sleep the thread until 100 ms has elapsed.
				NextUpdateTime = DateTime.UtcNow.AddMilliseconds(110);
			}
		}
		catch (Exception ex)
		{
			Serilog.Log.Error(ex, "An error was encountered while saving the download progress to JSON");
		}
	}

	/// <summary> Set a different <see cref="System.Uri"/> to the same file targeted by this instance of <see cref="NetworkFileStream"/> </summary>
	/// <param name="uriToSameFile">New <see cref="System.Uri"/> host must match existing host.</param>
	public void SetUriForSameFile(Uri uriToSameFile)
	{
		ArgumentValidator.EnsureNotNullOrWhiteSpace(uriToSameFile?.AbsoluteUri, nameof(uriToSameFile));

		if (Path.GetFileName(uriToSameFile.LocalPath) != Path.GetFileName(Uri.LocalPath))
			throw new ArgumentException($"New uri to the same file must have the same file name.");
		if (uriToSameFile.Host != Uri.Host)
			throw new ArgumentException($"New uri to the same file must have the same host.\r\n Old Host :{Uri.Host}\r\nNew Host: {uriToSameFile.Host}");
		if (DownloadTask is not null)
			throw new InvalidOperationException("Cannot change Uri after download has started.");

		Uri = uriToSameFile;
	}

	/// <summary> Begins downloading <see cref="Uri"/> to <see cref="SaveFilePath"/> in a background thread. </summary>
	/// <returns>The downloader <see cref="Task"/></returns>
	public async Task BeginDownloadingAsync()
	{
		if (ContentLength != 0 && WritePosition == ContentLength)
		{
			DownloadTask = Task.CompletedTask;
			return;
		}

		if (ContentLength != 0 && WritePosition > ContentLength)
		{
			Serilog.Log.Logger.Warning(
				"Partial download {File} write position (0x{WritePosition:X10}) exceeds recorded content length (0x{ContentLength:X10}). Discarding partial data and starting over.",
				SaveFilePath, WritePosition, ContentLength);
			resetPartialDownload();
		}

		//Initiate connection with the first request block and
		//get the total content length before returning.
		var client = new HttpClient();
		BlockResponse response;
		try
		{
			response = await RequestNextByteRangeAsync(client);
		}
		catch (RangeNotSatisfiableException) when (WritePosition > 0)
		{
			Serilog.Log.Logger.Warning(
				"Partial download {File} write position (0x{WritePosition:X10}) was rejected by server (416 Range Not Satisfiable). Discarding partial data and starting over.",
				SaveFilePath, WritePosition);
			resetPartialDownload();
			response = await RequestNextByteRangeAsync(client);
		}

		if (isResumeMismatch(response))
		{
			Serilog.Log.Logger.Warning(
				"Partial download {File} cannot be resumed (old size: 0x{OldLength:X10}, new size: 0x{NewLength:X10}, old ETag: {OldETag}, new ETag: {NewETag}). Discarding partial data and starting over.",
				SaveFilePath, ContentLength, response.FileSize, ETag, response.ETag);
			response.Dispose();
			resetPartialDownload();
			response = await RequestNextByteRangeAsync(client);
		}

		ContentLength = response.FileSize;
		ETag ??= response.ETag;

		_downloadedPiece = new EventWaitHandle(false, EventResetMode.AutoReset);
		//Hand off the client and the open request to the downloader to download and write data to file.
		DownloadTask = Task.Run(() => DownloadLoopInternal(client, response), _cancellationSource.Token);

		void resetPartialDownload()
		{
			WritePosition = 0;
			ContentLength = 0;
			ETag = null;
			_writeFile.SetLength(0);
			_writeFile.Position = 0;
			_readFile.Position = 0;
		}
	}

    // avoid infinite retry loops if the server consistently fails for a particular title
    private const int MAX_TLS_RETRIES = 5;
    private const int MAX_EOF_RETRIES = 5;

    private sealed class PrematureEofException(string message) : WebException(message);
    private sealed class RangeNotSatisfiableException(string message) : WebException(message);

    private bool isResumeMismatch(BlockResponse response)
        => (ContentLength != 0 && ContentLength != response.FileSize)
        || (WritePosition > 0 && ETag is not null && response.ETag is not null && ETag != response.ETag)
        || WritePosition > response.FileSize;

    private async Task DownloadLoopInternal(HttpClient client, BlockResponse blockResponse)
	{
		try
		{
			var startPosition = WritePosition;

            var tlsRetryCount = 0;
            var eofRetryCount = 0;
            while (WritePosition < ContentLength && !IsCancelled)
			{
				try
				{
					await DownloadToFile(blockResponse);
					if (WritePosition < ContentLength && !IsCancelled)
					{
						if (WritePosition == startPosition)
							throw new WebException($"Download made no progress at position 0x{WritePosition:X10} of 0x{ContentLength:X10}.");
						(startPosition, blockResponse) = await resumeFromWritePositionAsync(client, blockResponse);
					}
				}
				catch (HttpIOException e)
					when (e.HttpRequestError is HttpRequestError.ResponseEnded
							&& WritePosition != startPosition
							&& WritePosition < ContentLength && !IsCancelled)
				{
					Serilog.Log.Logger.Debug($"The download connection ended before the file completed downloading all 0x{ContentLength:X10} bytes");
					(startPosition, blockResponse) = await resumeFromWritePositionAsync(client, blockResponse);
                }
                catch (IOException e)
                    when (e.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: -2146893008 }
                            && WritePosition != startPosition
                            && WritePosition < ContentLength && !IsCancelled
							&& ++tlsRetryCount <= MAX_TLS_RETRIES)
                {
                    Serilog.Log.Logger.Warning($"TLS decryption failure at position 0x{WritePosition:X10}. Reconnecting and resuming download.");
                    (startPosition, blockResponse) = await resumeFromWritePositionAsync(client, blockResponse);
                }
                catch (PrematureEofException)
                    when (WritePosition != startPosition
                            && WritePosition < ContentLength && !IsCancelled
                            && ++eofRetryCount <= MAX_EOF_RETRIES)
                {
                    Serilog.Log.Logger.Warning(
                        "Download stream from {Host} ended early at 0x{WritePosition:X10}/0x{ContentLength:X10} (retry {Retry}/{MaxRetries}). Reconnecting and resuming download.",
                        Uri.Host, WritePosition, ContentLength, eofRetryCount, MAX_EOF_RETRIES);
                    (startPosition, blockResponse) = await resumeFromWritePositionAsync(client, blockResponse);
                }
            }
		}
		catch (Exception ex)
		{
			//Don't throw from DownloadTask.
			//This task gets awaited in Dispose() and we don't want to have an unhandled exception there.
			Serilog.Log.Error(ex, "An error was encountered during the download process.");
			DownloadException = ex;
		}
		finally
		{
			_writeFile.Dispose();
			blockResponse.Dispose();
			client.Dispose();
		}
	}

	private async Task<(long StartPosition, BlockResponse NextBlock)> resumeFromWritePositionAsync(HttpClient client, BlockResponse currentBlock)
	{
		// Rewind file to last flush position before requesting the next byte range.
		_writeFile.Position = WritePosition;
		currentBlock.Dispose();
		var nextBlock = await RequestNextByteRangeAsync(client);

		if (isResumeMismatch(nextBlock))
		{
			nextBlock.Dispose();
			throw new WebException(
				$"Remote file at {Uri.Host} changed during download at position 0x{WritePosition:X10} " +
				$"(expected size: 0x{ContentLength:X10}, actual: 0x{nextBlock.FileSize:X10}, expected ETag: {ETag}, actual: {nextBlock.ETag}).");
		}

		ETag ??= nextBlock.ETag;
		Serilog.Log.Logger.Debug($"Resuming the file download starting at position 0x{WritePosition:X10}.");
		return (WritePosition, nextBlock);
	}

    private async Task<BlockResponse> RequestNextByteRangeAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Uri);

        //Just in case it snuck in the saved json (Issue #1232)
        RequestHeaders.Remove("Range");

        foreach (var header in RequestHeaders)
            request.Headers.Add(header.Key, header.Value);

        request.Headers.Add("Range", $"bytes={WritePosition}-");

        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _cancellationSource.Token);

        try
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                if (WritePosition != 0)
                    throw new WebException(
                        $"Server at {Uri.Host} ignored the requested byte range. " +
                        "Cannot resume this download from a full-file response.");

                var fileSize = response.Content.Headers.ContentLength ??
                    throw new WebException(
                        "The response did not contain a Content-Length.");

                return new BlockResponse(response, fileSize, fileSize, strongETag(response));
            }

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                throw new RangeNotSatisfiableException($"Server at {Uri.Host} responded with 416 Range Not Satisfiable at position 0x{WritePosition:X10}.");

            if (response.StatusCode != HttpStatusCode.PartialContent)
                throw new WebException($"Server at {Uri.Host} responded with unexpected status code: {response.StatusCode}.");

            var totalSize = response.Content.Headers.ContentRange?.Length ??
                throw new WebException("The response did not contain a total content length.");

            var rangeSize = response.Content.Headers.ContentLength ??
            throw new WebException($"The response did not contain a {nameof(response.Content.Headers.ContentLength)};");

            return new BlockResponse(response, rangeSize, totalSize, strongETag(response));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static string? strongETag(HttpResponseMessage response)
        => response.Headers.ETag is { IsWeak: false } tag ? tag.Tag : null;

    private readonly record struct BlockResponse(HttpResponseMessage Response, long BlockSize, long FileSize, string? ETag) : IDisposable
	{
		public void Dispose() => Response?.Dispose();
	}

	/// <summary> Download <see cref="Uri"/> to <see cref="SaveFilePath"/>.</summary>
	private async Task DownloadToFile(BlockResponse block)
	{
		var endPosition = WritePosition + block.BlockSize;
		using var networkStream = await block.Response.Content.ReadAsStreamAsync(_cancellationSource.Token);

		var downloadPosition = WritePosition;
		var nextFlush = downloadPosition + DATA_FLUSH_SZ;
		var buff = new byte[DOWNLOAD_BUFF_SZ];

		try
		{
			DateTime startTime = DateTime.UtcNow;
			long bytesReadSinceThrottle = 0;
			int bytesRead;
			do
			{
				bytesRead = await networkStream.ReadAsync(buff, _cancellationSource.Token);
				await _writeFile.WriteAsync(buff, 0, bytesRead, _cancellationSource.Token);

				downloadPosition += bytesRead;

				if (downloadPosition > nextFlush)
				{
					await _writeFile.FlushAsync(_cancellationSource.Token);
					WritePosition = downloadPosition;
					OnUpdate();
					nextFlush = downloadPosition + DATA_FLUSH_SZ;
					_downloadedPiece?.Set();
				}

				#region throttle

				bytesReadSinceThrottle += bytesRead;

				if (SpeedLimit >= MIN_BYTES_PER_SECOND && bytesReadSinceThrottle > SpeedLimit / THROTTLE_FREQUENCY)
				{
					var delayMS = (int)(startTime.AddSeconds(1d / THROTTLE_FREQUENCY) - DateTime.UtcNow).TotalMilliseconds;
					if (delayMS > 0)
						await Task.Delay(delayMS, _cancellationSource.Token);

					startTime = DateTime.UtcNow;
					bytesReadSinceThrottle = 0;
				}

				#endregion

			} while (downloadPosition < endPosition && !IsCancelled && bytesRead > 0);

			await _writeFile.FlushAsync(_cancellationSource.Token);
			WritePosition = downloadPosition;

			if (!IsCancelled && WritePosition < endPosition)
			{
				Serilog.Log.Logger.Warning(
					"Download stream ended early before expected endPosition. {@DebugInfo}",
					new { Host = Uri.Host, StatusCode = (int)block.Response.StatusCode, WritePosition, endPosition, ContentLength });
				throw new PrematureEofException($"Downloaded size (0x{WritePosition:X10}) is less than {nameof(ContentLength)} (0x{ContentLength:X10}).");
			}

			if (WritePosition > endPosition)
				throw new WebException($"Downloaded size (0x{WritePosition:X10}) is greater than {nameof(ContentLength)} (0x{ContentLength:X10}).");
		}
		catch (OperationCanceledException)
		{
			Serilog.Log.Information("Download was cancelled");
		}
		finally
		{
			_downloadedPiece?.Set();
			OnUpdate(waitForWrite: true);
		}
	}

	#endregion

	#region Download Stream Reader

	[JsonIgnore]
	public override bool CanRead => _readFile.CanRead;

	[JsonIgnore]
	public override bool CanSeek => _readFile.CanSeek;

	[JsonIgnore]
	public override bool CanWrite => false;

	[JsonIgnore]
	public override long Length
	{
		get
		{
			if (DownloadTask is null)
				throw new InvalidOperationException($"Background downloader must first be started by calling {nameof(BeginDownloadingAsync)}");
			return ContentLength;
		}
	}

	[JsonIgnore]
	public override long Position { get => _readFile.Position; set => Seek(value, SeekOrigin.Begin); }

	[JsonIgnore]
	public override bool CanTimeout => false;

	[JsonIgnore]
	public override int ReadTimeout { get => base.ReadTimeout; set => base.ReadTimeout = value; }

	[JsonIgnore]
	public override int WriteTimeout { get => base.WriteTimeout; set => base.WriteTimeout = value; }

	public override void Flush() => throw new InvalidOperationException();
	public override void SetLength(long value) => throw new InvalidOperationException();
	public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException();

	public override int Read(byte[] buffer, int offset, int count)
	{
		if (DownloadTask is null)
			throw new InvalidOperationException($"Background downloader must first be started by calling {nameof(BeginDownloadingAsync)}");

		var toRead = Math.Min(count, Length - Position);
		WaitToPosition(Position + toRead);
		return IsCancelled ? 0 : _readFile.Read(buffer, offset, count);
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		var newPosition = origin switch
		{
			SeekOrigin.Current => Position + offset,
			SeekOrigin.End => ContentLength + offset,
			_ => offset,
		};

		WaitToPosition(newPosition);
		return _readFile.Position = newPosition;
	}

	/// <summary>Blocks until the file has downloaded to at least <paramref name="requiredPosition"/>, then returns. </summary>
	/// <param name="requiredPosition">The minimum required flushed data length in <see cref="SaveFilePath"/>.</param>
	private void WaitToPosition(long requiredPosition)
	{
		while (WritePosition < requiredPosition
			&& DownloadTask?.IsCompleted is false
			&& !IsCancelled)
		{
			_downloadedPiece?.WaitOne(50);
		}
	}

	private bool disposed = false;

	/*
	 * https://learn.microsoft.com/en-us/dotnet/api/system.io.stream.dispose?view=net-7.0
	 * 
	 * In derived classes, do not override the Close() method, instead, put all of the
	 * Stream cleanup logic in the Dispose(Boolean) method.
	 */
	protected override void Dispose(bool disposing)
	{
		if (disposing && !Interlocked.CompareExchange(ref disposed, true, false))
		{
			_cancellationSource.Cancel();
			DownloadTask?.GetAwaiter().GetResult();
			_downloadedPiece?.Dispose();
			_cancellationSource?.Dispose();
			_readFile.Dispose();
			_writeFile.Dispose();
			OnUpdate(waitForWrite: true);
		}

		base.Dispose(disposing);
	}

	#endregion
}
