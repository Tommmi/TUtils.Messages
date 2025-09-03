using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common.Logging;
using TUtils.Messages.Common.Net;

namespace TUtils.Messages.Core.Net
{
	/// <summary>
	/// HTTP-based implementation of INetClient that provides reliable network communication
	/// for the TUtils.Messages distributed messaging framework.
	/// 
	/// This class implements the core network transport layer for client-to-server communication
	/// in distributed messaging scenarios, using HTTP as the underlying protocol with support
	/// for both textual and binary message payloads.
	/// 
	/// Key Features:
	/// - HTTP-based message transport using standard POST/GET operations
	/// - Support for both string and binary (byte array) message content
	/// - Automatic HTTP header management for client identification
	/// - Configurable HttpClient with support for custom configurations
	/// - Robust error handling with detailed failure code classification
	/// - Built-in cancellation support for long-running operations
	/// 
	/// HTTP Protocol Details:
	/// - Enqueue operations: HTTP POST to "/enqueue" endpoint
	/// - Dequeue operations: HTTP GET to "/dequeue" endpoint  
	/// - Client identification via custom HTTP header "netNodeAddress"
	/// - Content-Type handling: "application/json" and "application/octet-stream"
	/// - Keep-alive connections for improved performance
	/// 
	/// Error Classification:
	/// The client provides intelligent error classification for different HTTP status codes:
	/// - Success: HTTP 200 OK
	/// - Security: HTTP 203 (Non-Authoritative), 407 (Proxy Auth Required)
	/// - Timeout: HTTP 408 (Request Timeout), 504 (Gateway Timeout)  
	/// - Unavailable: HTTP 502 (Bad Gateway)
	/// - Access Rejected: All other 4xx/5xx status codes
	/// - Exception: Network errors, DNS failures, connection issues
	/// 
	/// Message Content Handling:
	/// - Automatic Content-Type detection and appropriate serialization
	/// - Binary data sent as "application/octet-stream"
	/// - Text data sent as default content type with JSON preference
	/// - Response content type determines deserialization strategy
	/// 
	/// Network Resilience:
	/// - Proper HttpClient lifecycle management with disposal
	/// - Cancellation token support for graceful shutdown
	/// - Exception handling with logging for network diagnostics
	/// - Connection reuse through keep-alive headers
	/// 
	/// Usage in Architecture:
	/// - Created by NetClientFactory for specific server endpoints
	/// - Used by NetClientQueue to provide HTTP transport for message queues
	/// - Enables ClientStandardEnvironment to connect to ServerStandardEnvironment instances
	/// - Supports multiple concurrent clients connecting to the same server
	/// 
	/// Performance Optimizations:
	/// - Reuses HttpClient connections through keep-alive
	/// - Supports custom HttpClient configuration for timeouts, proxies, etc.
	/// - Minimizes overhead through efficient content type handling
	/// 
	/// Example Usage:
	/// <code>
	/// var client = new NetHttpClient(
	///     new Uri("http://messageserver:8080"),
	///     clientNodeAddress,
	///     httpClient => httpClient.Timeout = TimeSpan.FromMinutes(5),
	///     cancellationToken);
	/// 
	/// // Send binary data
	/// var result = await client.Enqueue(messageBytes);
	/// if (result == NetActionResultEnum.Succeeded)
	/// {
	///     // Receive response
	///     var response = await client.Dequeue();
	///     if (response.Result == NetActionResultEnum.Succeeded)
	///         ProcessMessage(response.MessageContent);
	/// }
	/// </code>
	/// 
	/// Important Notes:
	/// - Always dispose to clean up HttpClient resources
	/// - Configure appropriate timeouts based on server long-polling settings
	/// - Handle network failures appropriately based on NetActionResultEnum
	/// - Ensure server endpoints match the expected "/enqueue" and "/dequeue" paths
	/// </summary>
	public class NetHttpClient : INetClient
	{
		public const string NetNodeAddressHttpHeaderValueName = "netNodeAddress";
		#region fields

		private readonly Uri _baseUri;
		private readonly INetNodeAddress _thisClientNodeAddress;
		private readonly CancellationToken _cancellationToken;
		private HttpClient _httpClient;

		#endregion

		#region constructor

		/// <summary>
		/// 
		/// </summary>
		/// <param name="baseUri"></param>
		/// <param name="thisClientNodeAddress"></param>
		/// <param name="additionalConfiguration">may be null</param>
		/// <param name="cancellationToken"></param>
		/// <param name="logger"></param>
		public NetHttpClient(
			Uri baseUri, 
			INetNodeAddress thisClientNodeAddress,
			Action<HttpClient> additionalConfiguration, 
			CancellationToken cancellationToken)
		{
			_baseUri = baseUri;
			_thisClientNodeAddress = thisClientNodeAddress;
			_cancellationToken = cancellationToken;
			Start(additionalConfiguration);
		}

		#endregion

		#region private Members

		private void Start(Action<HttpClient> additionalConfiguration)
		{
			Dispose();
			_httpClient = new HttpClient {BaseAddress = _baseUri};
			_httpClient.DefaultRequestHeaders.Accept.Add(
				new MediaTypeWithQualityHeaderValue("application/json"));
			_httpClient.DefaultRequestHeaders.Accept.Add(
				new MediaTypeWithQualityHeaderValue("application/octet-stream"));
			_httpClient.DefaultRequestHeaders.Connection.Add("keep-alive");
			additionalConfiguration?.Invoke(_httpClient);
		}

		private async Task<NetActionResultEnum> Enqueue(HttpRequestMessage request)
		{
			request.Headers.Add(NetNodeAddressHttpHeaderValueName, _thisClientNodeAddress.GetAsString());
			try
			{
				using (var responseMsg = await _httpClient.SendAsync(request, _cancellationToken))
				{
					if (!responseMsg.IsSuccessStatusCode)
						return GetFailureCode(responseMsg);

					return NetActionResultEnum.Succeeded;
				}
			}
			catch (Exception e)
			{
				this.Log().LogError(e:e);
				return NetActionResultEnum.Exception;
			}
		}

		private static NetActionResultEnum GetFailureCode(HttpResponseMessage responseMsg)
		{
			switch (responseMsg.StatusCode)
			{
				case HttpStatusCode.OK:
					return NetActionResultEnum.Succeeded;
				case HttpStatusCode.NonAuthoritativeInformation:
				case HttpStatusCode.ProxyAuthenticationRequired:
					return NetActionResultEnum.AccessRejectedSecurity;
				case HttpStatusCode.RequestTimeout:
				case HttpStatusCode.GatewayTimeout:
					return NetActionResultEnum.Timeout;
				case HttpStatusCode.BadGateway:
					return NetActionResultEnum.NodeNotAvailable;
				default:
					return NetActionResultEnum.AccessRejected;
			}
		}

		private static async Task<MessageContent> GetMessageContent(HttpResponseMessage response)
		{
			MessageContent messageContent;
			var contentType = response.Content.Headers.FirstOrDefault(headerVal => headerVal.Key == "Content-Type").Value?.FirstOrDefault();
			if (contentType == "application/octet-stream")
				messageContent = new ByteMessageContent(await response.Content.ReadAsByteArrayAsync());
			else
				messageContent = new StringMessageContent(await response.Content.ReadAsStringAsync());
			return messageContent;
		}

		#endregion

		#region INetClient

		async Task<NetActionResultEnum> INetClient.Enqueue(byte[] data)
		{
			using (var request = new HttpRequestMessage(HttpMethod.Post, "enqueue"))
			{
				request.Content = new ByteArrayContent(data);
				request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
				return await Enqueue(request);
			}
		}

		async Task<NetActionResultEnum> INetClient.Enqueue(string data)
		{
			using (var request = new HttpRequestMessage(HttpMethod.Post,"enqueue"))
			{
				request.Content = new StringContent(data);
				return await Enqueue(request);
			}
		}

		async Task<NetClientDequeueResult> INetClient.Dequeue()
		{
			using (var request = new HttpRequestMessage(HttpMethod.Get, "dequeue"))
			{
				request.Headers.Add(NetNodeAddressHttpHeaderValueName, _thisClientNodeAddress.GetAsString());
				var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _cancellationToken);
				if (!response.IsSuccessStatusCode)
				{
					return new NetClientDequeueResult(GetFailureCode(response), null);
				}

				var content = await GetMessageContent(response);
				return new NetClientDequeueResult(NetActionResultEnum.Succeeded, content);
			}
		}

		#endregion

		#region IDisposable

		public void Dispose()
		{
			_httpClient?.Dispose();
			_httpClient = null;
		}

		#endregion
	}
}
