using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LlmLauncher.Data;

namespace LlmLauncher.Core;

public static partial class ClientConnectionCheck
{
    internal static void RunSelfTest() => RunChecksAsync().GetAwaiter().GetResult();

    private static async Task RunChecksAsync()
    {
        const string secret = "selftest-private-api-key";
        Check(ClientConnectionInfo.FromPlan(null) is null, "missing plan has no connection info");
        var bound = Info(new EngineEndpoint("0.0.0.0", 8080), secret, "test-model");
        Check(bound.BaseUrl == "http://127.0.0.1:8080/v1", "bind address maps to client base URL");
        Check(Info(new EngineEndpoint("::1", 8081)).BaseUrl == "http://[::1]:8081/v1", "IPv6 URL is bracketed");
        Check(bound.HasApiKey && bound.MaskedApiKey == "***" && bound.GetApiKeyForExplicitCopy() == secret,
            "key has separate explicit copy access");
        Check(!bound.AuthenticationText.Contains(secret, StringComparison.Ordinal)
            && !bound.ToString().Contains(secret, StringComparison.Ordinal)
            && !bound.BuildPowerShellExample().Contains(secret, StringComparison.Ordinal), "default text excludes secret");
        Check(bound.BuildPowerShellExample().Contains("$env:LLM_API_KEY", StringComparison.Ordinal)
            && !Info(new EngineEndpoint("localhost", 8080)).BuildPowerShellExample().Contains("Authorization", StringComparison.Ordinal),
            "sample uses environment key only when needed");
        var presetKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in ClientConnectionPreset.All)
        {
            Check(presetKeys.Add(preset.Key) && preset.DisplayName.Length > 0 && preset.SettingsPath.Length > 0
                && preset.BaseUrlFieldLabel.Length > 0 && preset.ModelIdFieldLabel.Length > 0 && preset.ApiKeyFieldLabel.Length > 0,
                "client preset is complete and unique");
            var presetText = preset.BuildConfigText(bound);
            Check(presetText.Contains(preset.DisplayName, StringComparison.Ordinal)
                && presetText.Contains(preset.SettingsPath, StringComparison.Ordinal)
                && presetText.Contains(bound.ModelId, StringComparison.Ordinal)
                && presetText.Contains(preset.ResolveBaseUrl(bound), StringComparison.Ordinal)
                && !presetText.Contains(secret, StringComparison.Ordinal),
                "client preset text maps fields without exposing secret");
            Check(!presetText.Contains("https://", StringComparison.Ordinal),
                "client preset never embeds an external link");
            Check(preset.ResolveBaseUrl(bound) == (preset.UseHostRootUrl ? "http://127.0.0.1:8080" : bound.BaseUrl),
                "client preset resolves host-root or /v1 base URL as needed");
            Check(!preset.BuildConfigText(Info(new EngineEndpoint("localhost", 8080))).Contains("Bearer", StringComparison.Ordinal),
                "client preset shows no key when none is configured");
        }
        Check(ClientConnectionPreset.All.Count >= 4, "common local client presets are present");

        var progress = new TestProgress();
        using (var listOnly = new CheckServer(request =>
        {
            Check(request.Method == "GET" && request.Path == "/v1/models", "refresh sends only a model-list GET");
            return Models;
        }))
        {
            var result = await ReadModelsAsync(Info(listOnly.Endpoint), CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Success && result.ModelsAvailable
                && result.ModelId == "server-model" && !result.ReceivedFirstToken && !result.StreamCompleted
                && listOnly.RequestCount == 1, "model refresh never generates or claims generation success");
        }
        using (var server = new CheckServer(request =>
        {
            Check(request.Authorization == "Bearer " + secret, "both requests carry current run key");
            if (request.Path == "/v1/models") return Models;
            Check(request.Method == "POST" && request.Path == "/v1/chat/completions", "generation targets chat endpoint once");
            using var body = JsonDocument.Parse(request.Body);
            var root = body.RootElement;
            Check(root.GetProperty("model").GetString() == "server-model", "actual model ID replaces stale ID");
            Check(root.GetProperty("max_tokens").GetInt32() == MaxTokens && root.GetProperty("stream").GetBoolean(),
                "generation is short and streamed");
            Check(!root.TryGetProperty("stream_options", out _) && !root.TryGetProperty("reasoning_effort", out _),
                "check does not assume optional engine fields");
            Check(root.GetProperty("messages")[0].GetProperty("content").GetString() == Prompt, "fixed harmless prompt");
            return Sse("data: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\n"
                + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n");
        }))
        {
            var result = await CheckAsync(Info(server.Endpoint, secret, "stale-id"), progress, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Success && result.ModelsAvailable && result.ReceivedFirstToken
                && result.StreamCompleted && result.ModelId == "server-model" && result.FirstTokenMilliseconds >= 0,
                "all three proof points are required for success");
            Check(server.RequestCount == 2, "one model-list request and one generation request");
            Check(progress.Stages.Count == 5 && progress.Stages[0] == ClientConnectionStage.CheckingModels
                && progress.Stages[3] == ClientConnectionStage.FirstTokenReceived
                && progress.Stages[4] == ClientConnectionStage.Completed, "progress reports actual milestones in order");
        }

        using (var denied = new CheckServer(_ => new TestReply(401, "application/json", secret)))
        {
            var result = await CheckAsync(Info(denied.Endpoint, secret), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Failed && result.HttpStatusCode == 401
                && !result.ModelsAvailable && denied.RequestCount == 1, "auth rejection does not send generation");
            Check(!result.Message.Contains(secret, StringComparison.Ordinal), "HTTP failure never echoes response credentials");
        }

        using (var missing = new CheckServer(_ => new TestReply(200, "application/json", "{\"data\":[]}")))
        {
            var result = await CheckAsync(Info(missing.Endpoint), null, CancellationToken.None).ConfigureAwait(false);
            Check(!result.ModelsAvailable && missing.RequestCount == 1 && result.Outcome == ClientConnectionOutcome.Failed,
                "empty model list cannot trigger generation with guessed ID");
        }

        using (var invalid = new CheckServer(_ => new TestReply(200, "application/json", "not JSON")))
        {
            var result = await CheckAsync(Info(invalid.Endpoint), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Failed && !result.ModelsAvailable, "malformed model list is rejected");
        }

        using (var redirect = new CheckServer(_ => new TestReply(302, "text/plain", "", Location: "http://127.0.0.1:1/")))
        {
            var result = await CheckAsync(Info(redirect.Endpoint, secret), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Failed && result.HttpStatusCode == 302
                && redirect.RequestCount == 1, "redirects are not followed");
        }

        using (var oversized = new CheckServer(_ => new TestReply(200, "application/json", new string(' ', MaxModelsCharacters + 1))))
        {
            var result = await CheckAsync(Info(oversized.Endpoint), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Failed && !result.ModelsAvailable,
                "model-list read has a fixed upper bound");
        }

        await CheckStream("data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"thinking\"}}]}\n\n"
            + "data: [DONE]\n\n", ClientConnectionOutcome.Success, true, true, "reasoning text counts as first token").ConfigureAwait(false);
        await CheckStream("data: {\"choices\":[{\"delta\":{\"content\":\"O\"}}]}\n\n",
            ClientConnectionOutcome.Failed, true, false, "content followed by EOF is incomplete").ConfigureAwait(false);
        await CheckStream("data: [DONE]\n\n", ClientConnectionOutcome.Failed, false, true,
            "empty completed stream does not pass").ConfigureAwait(false);
        await CheckStream("data: invalid JSON\n\n", ClientConnectionOutcome.Failed, false, false,
            "malformed stream does not pass").ConfigureAwait(false);
        await CheckStream("data: " + new string(' ', MaxEventCharacters + 1) + "\n\n",
            ClientConnectionOutcome.Failed, false, false, "oversized SSE line is bounded before materialization").ConfigureAwait(false);
        await CheckStream("data: {\"error\":{\"message\":\"private detail\"}}\n\n", ClientConnectionOutcome.Failed, false, false,
            "error event does not pass").ConfigureAwait(false);
        await CheckStream("data: {\"choices\":[\n"
            + "data: {\"delta\":{\"content\":\"OK\"},\"finish_reason\":\"length\"}]}\n\n",
            ClientConnectionOutcome.Success, true, true, "multiline SSE and token-limit completion").ConfigureAwait(false);

        using (var rejected = new CheckServer(r => r.Path == "/v1/models" ? Models : new TestReply(500, "text/plain", secret)))
        {
            var result = await CheckAsync(Info(rejected.Endpoint, secret), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.ModelsAvailable && !result.ReceivedFirstToken && result.HttpStatusCode == 500
                && !result.Message.Contains(secret, StringComparison.Ordinal), "generation HTTP failure preserves stages without body echo");
        }

        using (var notStreamed = new CheckServer(r => r.Path == "/v1/models" ? Models : new TestReply(200, "application/json", "{}")))
        {
            var result = await CheckAsync(Info(notStreamed.Endpoint), null, CancellationToken.None).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Failed && !result.StreamCompleted,
                "non-streaming JSON response does not prove streaming generation");
        }

        using (var slow = new CheckServer(r => r.Path == "/v1/models" ? Models : Sse("", TimeSpan.FromSeconds(5))))
        {
            var result = await CheckAsync(Info(slow.Endpoint), null, CancellationToken.None, TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.TimedOut, "whole-operation timeout covers waiting for generation headers");
        }

        using (var slowBody = new CheckServer(r => r.Path == "/v1/models" ? Models :
            new TestReply(200, "text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"O\"}}]}\n\n",
                TimeSpan.FromSeconds(5), DelayAfterBody: true)))
        {
            var result = await CheckAsync(Info(slowBody.Endpoint), null, CancellationToken.None,
                TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.TimedOut && !result.StreamCompleted,
                "timeout also interrupts an unfinished response body");
        }

        using (var slow = new CheckServer(r => r.Path == "/v1/models" ? Models : Sse("", TimeSpan.FromSeconds(5))))
        using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(250)))
        {
            var result = await CheckAsync(Info(slow.Endpoint), null, cancel.Token).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Cancelled, "user cancellation is distinct from timeout");
        }

        using (var untouched = new CheckServer(_ => Models))
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            var result = await CheckAsync(Info(untouched.Endpoint), null, cancel.Token).ConfigureAwait(false);
            Check(result.Outcome == ClientConnectionOutcome.Cancelled && untouched.RequestCount == 0,
                "pre-cancelled check sends nothing");
        }
    }

    private static async Task CheckStream(string body, ClientConnectionOutcome outcome, bool first, bool completed, string name)
    {
        using var server = new CheckServer(r => r.Path == "/v1/models" ? Models : Sse(body));
        var result = await CheckAsync(Info(server.Endpoint), null, CancellationToken.None).ConfigureAwait(false);
        Check(result.Outcome == outcome && result.ReceivedFirstToken == first && result.StreamCompleted == completed, name);
    }

    private static readonly TestReply Models = new(200, "application/json", "{\"data\":[{\"id\":\"server-model\"}]}");
    private static TestReply Sse(string body, TimeSpan delay = default) => new(200, "text/event-stream", body, delay);

    private static ClientConnectionInfo Info(EngineEndpoint endpoint, string? key = null, string? model = null)
        => ClientConnectionInfo.FromPlan(new LaunchPlan
        {
            EngineName = "selftest", EngineDisplay = "selftest", ModelDisplay = "selftest", ModelPath = "test.gguf",
            ModelFormat = "gguf", BinaryPath = "test.exe", WorkingDirectory = Environment.CurrentDirectory,
            Arguments = Array.Empty<string>(), Environment = new Dictionary<string, string>(), DisplayCommand = "test",
            LogCommand = "test", LaunchFingerprint = "selftest", Endpoint = endpoint, ApiKey = key,
            Capabilities = EngineCapabilities.Create("gguf", "-m", "none", false, "none", false, "/", null, null),
        }, model)!;

    private sealed class TestProgress : IProgress<ClientConnectionProgress>
    {
        public List<ClientConnectionStage> Stages { get; } = new();
        public void Report(ClientConnectionProgress value) => Stages.Add(value.Stage);
    }

    private sealed record TestRequest(string Method, string Path, string Authorization, string Body);
    private sealed record TestReply(int Status, string ContentType, string Body, TimeSpan Delay = default,
        string? Location = null, bool DelayAfterBody = false);

    private sealed class CheckServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _server;
        private int _requestCount;
        public EngineEndpoint Endpoint { get; }
        public int RequestCount => Volatile.Read(ref _requestCount);

        public CheckServer(Func<TestRequest, TestReply> handler)
        {
            _listener.Start();
            Endpoint = new EngineEndpoint("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);
            _server = Serve(handler);
        }

        private async Task Serve(Func<TestRequest, TestReply> handler)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, true);
                    var requestLine = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) ?? string.Empty;
                    var parts = requestLine.Split(' ');
                    var length = 0;
                    var authorization = string.Empty;
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false)))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            length = int.Parse(line.AsSpan(15).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                        if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) authorization = line[14..].Trim();
                    }
                    Check(length >= 0 && length < 65536 && parts.Length >= 2, "loopback request shape");
                    var payload = new char[length];
                    var read = 0;
                    while (read < length)
                    {
                        var n = await reader.ReadAsync(payload.AsMemory(read), _stop.Token).ConfigureAwait(false);
                        if (n == 0) throw new EndOfStreamException();
                        read += n;
                    }
                    Interlocked.Increment(ref _requestCount);
                    var reply = handler(new TestRequest(parts[0], parts[1], authorization, new string(payload)));
                    if (reply.Delay > TimeSpan.Zero && !reply.DelayAfterBody)
                        await Task.Delay(reply.Delay, _stop.Token).ConfigureAwait(false);
                    var body = Encoding.UTF8.GetBytes(reply.Body);
                    var contentLength = body.Length + (reply.DelayAfterBody ? 1 : 0);
                    var headers = $"HTTP/1.1 {reply.Status} Test\r\nContent-Type: {reply.ContentType}\r\nContent-Length: {contentLength}\r\nConnection: close\r\n"
                                + (reply.Location is null ? string.Empty : "Location: " + reply.Location + "\r\n") + "\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), _stop.Token).ConfigureAwait(false);
                    await stream.WriteAsync(body, _stop.Token).ConfigureAwait(false);
                    if (reply.DelayAfterBody) await Task.Delay(reply.Delay, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (SocketException) when (_stop.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _server.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            finally { _stop.Dispose(); }
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("ClientConnectionCheck selftest failed: " + name);
    }
}
