using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using ModelContextProtocol.Client;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Diagnostics;


#pragma warning disable IDE0161 // Convert to file-scoped namespace
namespace mcpcanceltest {
#pragma warning restore IDE0161 // Convert to file-scoped namespace
	internal class Program {
		private static Task server;
		private static Task client;
		private const bool COLOR = false;

		public enum TEST_TYPE {
			CancelToken,
			DisposeMCSClient,
			DisposeSocket,
		}
		public static bool DEBUG { get; private set; }
		public static TEST_TYPE TestType { get; private set; }

		private static void ConsolePrint(String msg, ConsoleColor Color = ConsoleColor.Yellow) {
			if (COLOR)
				Console.ForegroundColor = Color;
			Console.WriteLine($"{DateTime.Now.ToString().PadRight(30, '=')}> {msg}");
			if (COLOR)
				Console.ResetColor();
		}
		public static void PrintOnCancel(CancellationToken token, String desc) {
			token.Register(() => ConsolePrint($"Token cancel request for: {desc}", ConsoleColor.Cyan));
			ConsolePrint($"Token event registered for: {desc}");
		}
		static bool GrabFlag(ref string[] args, String arg) {
			var argCnt = args.Length;
			args = args.Except([arg], StringComparer.OrdinalIgnoreCase).ToArray();
			return argCnt != args.Length;
		}
		static async Task Main(string[] args) {


			DEBUG = GrabFlag(ref args, "--DEBUG");
			TestType = TEST_TYPE.CancelToken;
			if (GrabFlag(ref args, "--disposeMCS"))
				TestType = TEST_TYPE.DisposeMCSClient;
			if (GrabFlag(ref args, "--disposeSocket"))
				TestType = TEST_TYPE.DisposeSocket;

			var mode = args.Length > 0 ? args[0] : "both";
			ConsolePrint($"######Starting up TEST: {TestType} client/server mode: {mode} for version: { FileVersionInfo.GetVersionInfo(typeof(McpServerToolTypeAttribute).Assembly.Location).ProductVersion}");
			var builder = WebApplication.CreateBuilder(args);
			builder.Logging.SetMinimumLevel(DEBUG ? LogLevel.Trace : LogLevel.Error);
			builder.Services.AddMcpServer()
				.WithHttpTransport()
				.WithToolsFromAssembly();
			var app = builder.Build();

			app.MapMcp();
			if (mode == "both" || mode == "server")
				server = app.RunAsync("http://localhost:3001");
			try {
				if (mode == "both" || mode == "client")
					client = StartClient();
			} catch (Exception ex) {
				Console.WriteLine("Client exception: " + ex.Message);
			}
			server ??= Task.CompletedTask;
			client ??= Task.CompletedTask;
			var runtimeTask = Task.Delay(TimeSpan.FromSeconds(12));
			await Task.WhenAny(Task.WhenAll(runtimeTask, client), server);
			Console.WriteLine($"Done, Tasks Completed:\n\tRuntime Delay: {runtimeTask.IsCompleted}\n\tServer: {server.IsCompleted}\n\tClient: {client.IsCompleted}");
		}

		private static async Task StartClient() {
			await Task.Delay(1000);
			var sockets = new List<System.Net.Sockets.Socket>();
			var handler = new SocketsHttpHandler {
				ConnectCallback = async (context, cancellationToken) => {
					var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
					try {
						await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
						lock (sockets) { sockets.Add(socket); }
						return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
					} catch {
						socket.Dispose();
						throw;
					}
				}
			};
			var httpClient = new HttpClient(handler);
			var client = await McpClient.CreateAsync(new HttpClientTransport(new() {
				Endpoint = new Uri("http://localhost:3001")
			}, httpClient));
			using var tsc = new CancellationTokenSource(TimeSpan.FromSeconds(4));
			if (TestType == TEST_TYPE.CancelToken)
				PrintOnCancel(tsc.Token, "CLIENT CTS Token");

			try {
				var toolTask = client.CallToolAsync("echo",
					new Dictionary<string, object>() { ["message"] = "Hello MCP!" },
					cancellationToken: TestType != TEST_TYPE.CancelToken ? default : tsc.Token
				);
				if (TestType == TEST_TYPE.CancelToken)
					ConsolePrint($"Result: {await toolTask}");
				else {
					await Task.Delay(2000);
					if (TestType == TEST_TYPE.DisposeSocket) {
						foreach (var s in sockets){
							try{
								s.Close();
							}catch { }
						}
					} else if (TestType == TEST_TYPE.DisposeMCSClient)
						await client.DisposeAsync();
					var res = await toolTask;
					var err = $"Should not get here toolTask should have thrown an exception when awaited but got result: {res.Content.First()}";
					Console.WriteLine(err);
					throw new Exception(err);

				}
			} catch (OperationCanceledException) {
				ConsolePrint("Client successfully caught OperationCanceledException. Client-side cancellation works!");
			} catch (Exception ex) {
				ConsolePrint($"Client caught exception: {ex.GetType()} Message: {ex.Message}");
			}
		}
		[McpServerToolType]
		public static class EchoTool {
			[McpServerTool, Description("Echoes the message back to the client.")]
			public static async Task<string> Echo(string message, CancellationToken cancelToken) {
				PrintOnCancel(cancelToken, "SERVER Echo Token");
				ConsolePrint("Server Side Echo Request Started");
				for (var x = 0; x < 10; x++) {
					if (cancelToken.IsCancellationRequested) {
						ConsolePrint($"Server got cancelToken cancel (SUCCESS)");
						return "Got Cancel";
					}
					await Task.Delay(1000);
				}
				ConsolePrint($"Server request done normally (CANCEL FAILURE) cancelToken.CanBeCanceled: {cancelToken.CanBeCanceled}  cancelToken.IsCancellationRequested: {cancelToken.IsCancellationRequested}");
				return $"hello from server {message}";
			}
		}
	}
}
