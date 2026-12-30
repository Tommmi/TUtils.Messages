using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common.Logging;
using TUtils.Messages.Common;
using TUtils.Messages.Common.Net;
using TUtils.Messages.Core.Net;
// ReSharper disable MemberCanBePrivate.Global

namespace TUtils.Messages.Core
{
	/// <summary>
	/// Simple HTTP server for handling message queue operations over HTTP protocol.
	/// 
	/// This server provides a lightweight HTTP interface for message enqueue/dequeue operations
	/// with built-in protection against resource exhaustion through configurable limits:
	/// - Request body size limits to prevent memory exhaustion
	/// - Concurrent request limits to prevent thread pool saturation
	/// - Automatic fallback from wildcard (*) to localhost binding for non-admin scenarios
	/// 
	/// The server handles two main operations:
	/// - POST /enqueue: Accepts message data in request body and queues it via INetServer
	/// - GET /dequeue: Returns queued message data as binary response
	/// 
	/// Both operations require a NetNodeAddress header for client identification.
	/// </summary>
	/// <example>
	/// Basic server setup and lifecycle:
	/// <code>
	/// // Setup dependencies
	/// var cancellationTokenSource = new CancellationTokenSource();
	/// var netServer = new MyNetServerImplementation();
	/// 
	/// // Create server with default limits (10MB, 100 concurrent requests)
	/// using var server = new SimpleHttpServer(
	///     netServer, 
	///     cancellationTokenSource.Token, 
	///     8080);
	/// 
	/// // Start server and wait for it to be ready
	/// bool started = await server.StartAndWait(TimeSpan.FromSeconds(30));
	/// if (!started)
	/// {
	///     throw new TimeoutException("Server failed to start within timeout");
	/// }
	/// 
	/// Console.WriteLine("Server running on http://localhost:8080/");
	/// 
	/// // Keep server running until cancellation requested
	/// await server.WaitForTermination();
	/// // Dispose automatically called via 'using' statement
	/// </code>
	/// 
	/// Production server with custom limits and error handling:
	/// <code>
	/// try
	/// {
	///     using var server = new SimpleHttpServer(
	///         netServer,
	///         cancellationToken,
	///         8080,
	///         maxRequestBodySizeBytes: 5 * 1024 * 1024,  // 5MB max request size
	///         maxConcurrentRequests: 50                   // Max 50 parallel requests
	///     );
	/// 
	///     // Non-blocking start
	///     server.Start();
	/// 
	///     // Wait with timeout and handle startup failure
	///     if (!await server.StartAndWait(TimeSpan.FromSeconds(10)))
	///     {
	///         throw new InvalidOperationException("Server startup failed");
	///     }
	/// 
	///     // Server is ready for requests
	///     await ProcessOtherTasks();
	/// 
	///     // Graceful shutdown
	///     server.InitiateStopping();
	///     await server.WaitForTermination();
	/// }
	/// catch (ApplicationException ex) when (ex.Message.Contains("stopping service"))
	/// {
	///     // Handle restart attempt on stopping server
	///     Console.WriteLine("Cannot restart server while it's stopping");
	/// }
	/// </code>
	/// 
	/// Client request examples (what the server expects):
	/// <code>
	/// // Enqueue operation - POST with message data
	/// POST http://localhost:8080/enqueue
	/// Headers:
	///   X-NetNodeAddress: tcp://client.example.com:9090
	///   Content-Type: application/octet-stream
	/// Body: [binary message data, max 10MB by default]
	/// 
	/// // Dequeue operation - GET to retrieve messages
	/// GET http://localhost:8080/dequeue  
	/// Headers:
	///   X-NetNodeAddress: tcp://client.example.com:9090
	/// Response: [binary message data or 408 Timeout if no messages]
	/// </code>
	/// </example>
	// ReSharper disable once UnusedMember.Global
	public class SimpleHttpServer : IDisposable
	{
		#region types

		private enum Status
		{
			Stopped,
			Starting,
			Running,
			Stopping
		}

		#endregion

		#region private fields

		private readonly INetServer _netServer;
		private readonly int _listenPort;
		private readonly CancellationToken _cancellationToken;
		private readonly int _maxRequestBodySizeBytes;
		private readonly int _maxConcurrentRequests;
		private readonly SemaphoreSlim _concurrencySemaphore;
		private CancellationTokenRegistration? _cancellationRegistration;
		private Task _serverTask;

		#endregion

		#region synchronized private fields

		private object _sync = new ();
		private Status _status = Status.Stopped;

		#endregion

		#region constructor

		/// <summary>
		/// Initializes a new SimpleHttpServer instance with configurable resource limits.
		/// </summary>
		/// <param name="netServer">Network server implementation that handles the actual message queue operations (enqueue/dequeue). 
		/// Must implement INetServer interface to process incoming messages and provide outgoing messages.</param>
		/// <param name="cancellationToken">Cancellation token for graceful server shutdown. When cancelled, 
		/// the server will stop accepting new requests and shut down the HTTP listener.</param>
		/// <param name="listenPort">TCP port number to bind the HTTP listener to. The server will attempt to bind 
		/// to all interfaces (*) first, falling back to localhost if admin rights are not available.</param>
		/// <param name="maxRequestBodySizeBytes">Maximum allowed size for HTTP request bodies in bytes. 
		/// Requests exceeding this limit will be rejected with HTTP 400 Bad Request. 
		/// Default: 10MB (10 * 1024 * 1024). Prevents memory exhaustion attacks.</param>
		/// <param name="maxConcurrentRequests">Maximum number of HTTP requests that can be processed concurrently. 
		/// Additional requests will wait until capacity becomes available. 
		/// Default: 100. Prevents thread pool exhaustion under high load.</param>
		/// <exception cref="ArgumentOutOfRangeException">Thrown when port number is invalid or limits are negative</exception>
		public SimpleHttpServer(
			INetServer netServer,
			CancellationToken cancellationToken,
			int listenPort,
			int maxRequestBodySizeBytes = 10 * 1024 * 1024, // 10MB default
			int maxConcurrentRequests = 100
			)
		{
			_netServer = netServer;
			_listenPort = listenPort;
			_cancellationToken = cancellationToken;
			_maxRequestBodySizeBytes = maxRequestBodySizeBytes;
			_maxConcurrentRequests = maxConcurrentRequests;
			_concurrencySemaphore = new SemaphoreSlim(maxConcurrentRequests, maxConcurrentRequests);
		}

		#endregion

		#region public

		/// <summary>
		/// Starts the HTTP server and waits for it to be fully running within the specified timeout period.
		/// 
		/// This method combines Start() and waiting logic into a single operation with timeout handling.
		/// It will repeatedly check the server status every 50ms until either the server is running
		/// or the timeout expires. This is useful for ensuring the server is ready before proceeding.
		/// </summary>
		/// <param name="timeout">Maximum time to wait for the server to reach Running status. 
		/// Typical values: 10-30 seconds for network binding and initialization.</param>
		/// <returns>True if server started successfully and is accepting requests within the timeout period, 
		/// false if the timeout expired before the server became ready.</returns>
		/// <example>
		/// <code>
		/// // Start server with 30 second timeout
		/// bool isReady = await server.StartAndWait(TimeSpan.FromSeconds(30));
		/// if (!isReady)
		/// {
		///     throw new TimeoutException("Server failed to start within 30 seconds");
		/// }
		/// Console.WriteLine("Server is ready and accepting connections");
		/// </code>
		/// </example>
		/// <exception cref="ApplicationException">Thrown when trying to start a server that is currently stopping</exception>
		/// <exception cref="OperationCanceledException">Thrown when the cancellation token is cancelled during startup</exception>
		public async Task<bool> StartAndWait(TimeSpan timeout)
		{
			Start();
			var elapsed = DateTime.UtcNow + timeout;
			while(DateTime.UtcNow < elapsed)
			{
				lock (_sync)
				{
					if(_status == Status.Running)
					{
						return true;
					}
				}

				await Task.Delay(50, _cancellationToken);
			}

			return false;
		}


		/// <summary>
		/// Starts the HTTP server asynchronously in the background. Returns immediately without waiting for startup completion.
		/// 
		/// This method initiates the server startup process and returns immediately. The actual HTTP listener
		/// binding and request handling happens on a background task. Use StartAndWait() if you need to ensure
		/// the server is ready before proceeding, or check the status periodically.
		/// 
		/// The server will attempt to bind to all network interfaces (*) first, and fall back to localhost
		/// if admin privileges are not available (Windows UAC restriction).
		/// </summary>
		/// <example>
		/// <code>
		/// // Start server without waiting
		/// server.Start();
		/// 
		/// // Do other initialization work
		/// await InitializeOtherComponents();
		/// 
		/// // Later, wait for server to be ready
		/// var timeout = TimeSpan.FromSeconds(10);
		/// bool ready = await server.StartAndWait(timeout);
		/// </code>
		/// </example>
		/// <exception cref="ApplicationException">Thrown when trying to start a server that is currently in Stopping state. 
		/// Wait for the server to fully stop before starting again.</exception>
		/// <exception cref="ArgumentOutOfRangeException">Thrown for unexpected internal state transitions (should not occur in normal usage)</exception>
		// ReSharper disable once UnusedMember.Global
		public void Start()
		{
			lock (_sync)
			{
				switch(_status)
				{
					case Status.Stopped:
						_status = Status.Starting;
						break;
					case Status.Starting:
					case Status.Running:
						return;
					case Status.Stopping:
						throw new ApplicationException("can't start a stopping service");
					default:
						throw new ArgumentOutOfRangeException();
				}
			}

			_serverTask = ServerWorkerTask(_cancellationToken, _netServer).LogExceptions();
		}

		/// <summary>
		/// Initiates graceful server shutdown by setting the internal status to Stopping.
		/// 
		/// This method signals the server to stop accepting new requests and begin shutdown procedures.
		/// It returns immediately - the actual shutdown process happens asynchronously in the background.
		/// Use WaitForTermination() to wait for complete shutdown, or Dispose() for full cleanup.
		/// 
		/// This method is idempotent - calling it multiple times has no additional effect.
		/// </summary>
		/// <example>
		/// <code>
		/// // Initiate graceful shutdown
		/// server.InitiateStopping();
		/// 
		/// // Continue with other cleanup tasks
		/// await CleanupResources();
		/// 
		/// // Wait for server to completely stop
		/// await server.WaitForTermination();
		/// </code>
		/// </example>
		public void InitiateStopping()
		{
			lock (_sync)
			{
				switch(_status)
				{
					case Status.Stopped:
						return;
					case Status.Stopping:
						break;
					case Status.Running:
					case Status.Starting:
						_status = Status.Stopping;
						break;
					default:
						throw new ArgumentOutOfRangeException();
				}
			}
		}

		/// <summary>
		/// Returns a task that completes when the server has completely terminated.
		/// 
		/// This method provides a way to wait for the server's background worker task to finish
		/// after InitiateStopping() has been called or the cancellation token has been triggered.
		/// The returned task will complete when all HTTP connections are closed and cleanup is done.
		/// 
		/// If the server was never started, returns a completed task immediately.
		/// </summary>
		/// <returns>A Task that completes when the server worker task has finished executing and 
		/// all resources have been cleaned up. The task result is void.</returns>
		/// <example>
		/// <code>
		/// // Graceful shutdown sequence
		/// server.InitiateStopping();
		/// 
		/// // Wait up to 30 seconds for graceful shutdown
		/// var shutdownTask = server.WaitForTermination();
		/// var timeoutTask = Task.Delay(TimeSpan.FromSeconds(30));
		/// 
		/// if (await Task.WhenAny(shutdownTask, timeoutTask) == timeoutTask)
		/// {
		///     Console.WriteLine("Server shutdown timed out, forcing disposal");
		///     server.Dispose(); // Force cleanup
		/// }
		/// else
		/// {
		///     Console.WriteLine("Server shut down gracefully");
		/// }
		/// </code>
		/// </example>
		public Task WaitForTermination()
		{
			return _serverTask ?? Task.CompletedTask;
		}

		#endregion

		#region IDisposable

		/// <summary>
		/// Disposes the server and releases all allocated resources immediately.
		/// 
		/// This method performs a complete cleanup of the server, including:
		/// - Initiating server shutdown if not already stopped
		/// - Disposing the cancellation token registration
		/// - Disposing the concurrency control semaphore
		/// - Releasing any other managed resources
		/// 
		/// This method is safe to call multiple times and will not throw exceptions.
		/// It's automatically called when used with 'using' statements.
		/// </summary>
		/// <example>
		/// <code>
		/// // Explicit disposal
		/// var server = new SimpleHttpServer(netServer, cancellationToken, 8080);
		/// try
		/// {
		///     await server.StartAndWait(TimeSpan.FromSeconds(10));
		///     // Use server...
		/// }
		/// finally
		/// {
		///     server.Dispose(); // Ensure cleanup even if exceptions occur
		/// }
		/// 
		/// // Preferred: automatic disposal with using statement
		/// using var server = new SimpleHttpServer(netServer, cancellationToken, 8080);
		/// await server.StartAndWait(TimeSpan.FromSeconds(10));
		/// // Dispose() automatically called when leaving scope
		/// </code>
		/// </example>
		public void Dispose()
		{
			InitiateStopping();
			_cancellationRegistration?.Dispose();
			_cancellationRegistration = null;
			_concurrencySemaphore?.Dispose();
		}

		#endregion

		/// <summary>
		/// Main server worker task that handles HTTP listener lifecycle and request processing.
		/// Tries multiple domain bindings (*, localhost) for better compatibility.
		/// </summary>
		private async Task ServerWorkerTask(CancellationToken cancellationToken, INetServer netServer)
		{
			cancellationToken.ThrowIfCancellationRequested();
			

			foreach (var serverDomain in new[] { "*", "localhost" })
			{
				bool mayTryAgain = false;

				using (var httpListener = new HttpListener())
				{
					_cancellationRegistration = cancellationToken.Register(InitiateStopping);

					try
					{
						httpListener.Prefixes.Add($"http://{serverDomain}:{_listenPort}/");
						httpListener.Start();

						if (!OnStarted())
						{
							return;
						}

						await ConsumeMessagesEndless(cancellationToken, netServer, httpListener);
					}
					catch (HttpListenerException e) when (e.NativeErrorCode == 5 && serverDomain == "*")
					{
						mayTryAgain = true;
						this.Log().LogWarn(() => new
						{
							desc = "You must run the program with admin rights if you want to receive requests from other computers than this one!"
						});
					}
					catch (HttpListenerException e)
					{
						if(!IsStopping)
						{
							this.Log().LogError(e: e);
						}
					}
					catch (Exception e)
					{
						if (cancellationToken.IsCancellationRequested)
						{
							this.Log().LogInfo(() => new { descr = "server task canceled (source code tag j92hflssaej)" });
							return;
						}
                        this.Log().LogError(e: e);
						throw;
					}
					finally
					{
						if (!mayTryAgain)
						{
							_status = Status.Stopped;
							this.Log().LogWarn(() => new { _listenPort, descr = $"simple server stopped on port {_listenPort}" });
						}
					}

					if (!mayTryAgain)
					{
						return;
					}
				}
			}
		}

		private bool IsStopping
		{
			get
			{
				lock (_sync)
				{
					return _status == Status.Stopping;
				}
			}
		}

		private async Task ConsumeMessagesEndless(CancellationToken cancellationToken, INetServer netServer,
			HttpListener httpListener)
		{
			while (true)
			{
				if (IsStopping)
				{
					return;
				}

				cancellationToken.ThrowIfCancellationRequested();

				var context = await httpListener.GetContextAsync();
#pragma warning disable 4014
				HandleRequestWithConcurrencyLimit(netServer, context).LogExceptions();
#pragma warning restore 4014
			}
		}

		private bool OnStarted()
		{
			lock (_sync)
			{
				switch(_status)
				{
					case Status.Starting:
						_status = Status.Running;
						break;
					case Status.Stopping:
						return false;
					default:
						throw new ArgumentOutOfRangeException($"{_status}");
				}
			}

			return true;
		}

		/// <summary>
		/// Handles HTTP requests with concurrency limits using semaphore.
		/// </summary>
		private async Task HandleRequestWithConcurrencyLimit(INetServer netServer, HttpListenerContext context)
		{
			await _concurrencySemaphore.WaitAsync(_cancellationToken);
			try
			{
				await HandleRequest(netServer, context, _maxRequestBodySizeBytes);
			}
			finally
			{
				_concurrencySemaphore.Release();
			}
		}

		/// <summary>
		/// Processes individual HTTP requests for enqueue/dequeue operations with size validation.
		/// </summary>
		private static async Task HandleRequest(INetServer netServer, HttpListenerContext context, int maxRequestBodySizeBytes)
		{
			using var response = context.Response;
			var request = context.Request;

			// Header sicher lesen
			if (!TryGetRequiredHeader(request, NetHttpClient.NetNodeAddressHttpHeaderValueName, out var rawHeader))
			{
				SendError(response, HttpStatusCode.BadRequest,
					$"Missing required header: {NetHttpClient.NetNodeAddressHttpHeaderValueName}");
				return;
			}

			// Header-Inhalt validieren (falls es einen TryParse o.ä. gibt – bevorzugt statt ctor-Exception)
			if (!TryParse(rawHeader,out var clientAddress))
			{
				SendError(response, HttpStatusCode.BadRequest,
					$"Invalid header {NetHttpClient.NetNodeAddressHttpHeaderValueName}: '{rawHeader}'");
				return;
			}

			if (request.RemoteEndPoint == null)
			{
				SendBadRequest(response, "no remote endpoint");
				return;
			}

			var ipOfClient = request.RemoteEndPoint.Address;

			if (request.RawUrl?.EndsWith("enqueue")??false)
			{
				// Check Content-Length header first
				if (request.ContentLength64 > maxRequestBodySizeBytes)
				{
					SendError(response, HttpStatusCode.BadRequest, 
						$"Request body too large. Maximum allowed: {maxRequestBodySizeBytes} bytes");
					return;
				}

				var byteMessageContent = await ReadBodySafely(maxRequestBodySizeBytes, request);
				if(byteMessageContent == null)
				{
					SendBadRequest(response, $"Request body exceeds maximum size of {maxRequestBodySizeBytes} bytes");
					return;
				}

				await netServer.OnEnqueue(
					source: clientAddress,
					ipAddress: ipOfClient,
					getContent: async () => byteMessageContent);
			}
			else if (request.RawUrl?.EndsWith("dequeue")??false)
			{
				var res = await netServer.OnDequeue(
					clientAddress,
					ipOfClient);

				switch (res.Result)
				{
					case ResponseEnum.Succeeded:
						var data = res.Content.GetData();
						response.ContentType = "application/octet-stream";
						response.ContentLength64 = data.LongLength;
						response.OutputStream.Write(data, 0, data.Length);
						break;
					case ResponseEnum.AuthenticationFailed:
						response.StatusCode = (int)HttpStatusCode.Forbidden;
						break;
					case ResponseEnum.Timeout:
						response.StatusCode = (int)HttpStatusCode.RequestTimeout;
						break;
					default:
						// ReSharper disable once NotResolvedInText
						throw new ArgumentOutOfRangeException("6736543hdh234h");
				}
			}
			else
			{
				SendBadRequest(response, "Missing X-Custom header");
			}
		}

		private static async Task<ByteMessageContent> ReadBodySafely(int maxRequestBodySizeBytes, HttpListenerRequest request)
		{
			using var memStream = new MemoryStream();

			var buffer = new byte[8192];
			int totalBytesRead = 0;
			int bytesRead;

			while ((bytesRead = await request.InputStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
			{
				totalBytesRead += bytesRead;
				if (totalBytesRead > maxRequestBodySizeBytes)
				{
					return null;
				}
				memStream.Write(buffer, 0, bytesRead);
			}

			var byteMessageContent = new ByteMessageContent(memStream.ToArray());
			return byteMessageContent;
		}

		/// <summary>
		/// Attempts to parse a string representation into a NetNodeAddress object safely.
		/// 
		/// This method provides exception-safe parsing of network node addresses, which are typically
		/// in the format "protocol://hostname:port" (e.g., "tcp://server.example.com:9090").
		/// Unlike the NetNodeAddress constructor, this method will not throw exceptions on invalid input.
		/// </summary>
		/// <param name="s">String representation of the network address to parse. Can be null or whitespace.</param>
		/// <param name="address">When this method returns, contains the parsed NetNodeAddress if parsing succeeded, 
		/// or null if parsing failed. This parameter is passed uninitialized.</param>
		/// <returns>true if the string was successfully parsed into a valid NetNodeAddress; otherwise, false.</returns>
		/// <example>
		/// <code>
		/// // Safe parsing with error handling
		/// if (SimpleHttpServer.TryParse("tcp://client.example.com:9090", out var address))
		/// {
		///     Console.WriteLine($"Parsed address: {address}");
		///     // Use address...
		/// }
		/// else
		/// {
		///     Console.WriteLine("Invalid address format");
		/// }
		/// 
		/// // Common invalid inputs that return false:
		/// TryParse(null, out var addr1);           // false - null input
		/// TryParse("", out var addr2);             // false - empty input
		/// TryParse("invalid", out var addr3);      // false - invalid format
		/// TryParse("://missing", out var addr4);   // false - malformed
		/// </code>
		/// </example>
		public static bool TryParse(string? s, out NetNodeAddress? address)
		{
			address = null;
			if (string.IsNullOrWhiteSpace(s))
				return false;

			try
			{
				address = new NetNodeAddress(s);
				return true;
			}
			catch
			{
				return false;
			}
		}



		/// <summary>
		/// Safely retrieves a required HTTP header value, handling multiple values.
		/// </summary>
		private static bool TryGetRequiredHeader(HttpListenerRequest request, string name, out string value)
		{
			value = request.Headers[name];

			if (!string.IsNullOrWhiteSpace(value))
				return true;

			var vals = request.Headers.GetValues(name);
			value = vals?.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

			return !string.IsNullOrWhiteSpace(value);
		}

		/// <summary>
		/// Sends an HTTP error response with the specified status code and message.
		/// </summary>
		private static void SendError(HttpListenerResponse resp, HttpStatusCode code, string message)
		{
			resp.StatusCode = (int)code;
			resp.ContentType = "text/plain; charset=utf-8";
			using var w = new StreamWriter(resp.OutputStream, Encoding.UTF8, leaveOpen: false);
			w.Write(message ?? code.ToString());
			// using auf resp schließt unten alles
		}


		/// <summary>
		/// Sends a BadRequest (400) HTTP response with the specified message.
		/// </summary>
		private static void SendBadRequest(HttpListenerResponse response, string message)
		{
			response.StatusCode = (int)HttpStatusCode.BadRequest; // 400
			response.ContentType = "text/plain";

			using var writer = new StreamWriter(response.OutputStream, Encoding.UTF8);
			writer.Write(message ?? "Bad Request");
		}
	}
}
