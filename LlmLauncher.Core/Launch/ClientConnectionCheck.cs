using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LlmLauncher.Core;

public enum ClientConnectionStage { CheckingModels, ModelsAvailable, WaitingForFirstToken, FirstTokenReceived, Completed }
public enum ClientConnectionOutcome { Success, Failed, TimedOut, Cancelled }

public sealed record ClientConnectionProgress(ClientConnectionStage Stage, string Message, string? ModelId = null);

/// <summary>手动生成自检的事实；不携带密钥、服务端原始错误正文或生成内容。</summary>
public sealed record ClientConnectionCheckResult(
    ClientConnectionOutcome Outcome,
    string Message,
    string ModelId = "",
    bool ModelsAvailable = false,
    bool ReceivedFirstToken = false,
    bool StreamCompleted = false,
    double? FirstTokenMilliseconds = null,
    int? HttpStatusCode = null);

/// <summary>主动兼容性检查，不改变引擎生命周期、主窗就绪口径或测速历史。</summary>
public static partial class ClientConnectionCheck
{
    public const string Prompt = "Reply with OK only.";
    public const int MaxTokens = 8;
    private const int MaxModelsCharacters = 262144;
    private const int MaxStreamCharacters = 262144;
    private const int MaxEventCharacters = 65536;
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>先读取实际模型 ID，再发固定的 8 token 流式请求；整个操作默认最多 30 秒。</summary>
    public static Task<ClientConnectionCheckResult> CheckAsync(ClientConnectionInfo connection,
        IProgress<ClientConnectionProgress>? progress, CancellationToken cancel, TimeSpan? timeout = null)
        => RunAsync(connection, progress, cancel, timeout, true);

    /// <summary>只刷新实际模型 ID，不发送任何生成请求。</summary>
    public static Task<ClientConnectionCheckResult> ReadModelsAsync(ClientConnectionInfo connection,
        CancellationToken cancel, TimeSpan? timeout = null)
        => RunAsync(connection, null, cancel, timeout, false);

    private static async Task<ClientConnectionCheckResult> RunAsync(ClientConnectionInfo connection,
        IProgress<ClientConnectionProgress>? progress, CancellationToken cancel, TimeSpan? timeout, bool generate)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        var modelId = string.Empty;
        var modelsAvailable = false;
        var firstToken = false;
        double? firstTokenMilliseconds = null;
        int? statusCode = null;
        var operation = "模型列表";
        var checkName = generate ? "生成自检" : "连接刷新";

        ClientConnectionCheckResult Result(ClientConnectionOutcome outcome, string message, bool completed = false)
            => new(outcome, message, modelId, modelsAvailable, firstToken, completed, firstTokenMilliseconds, statusCode);

        try
        {
            cts.Token.ThrowIfCancellationRequested();
            progress?.Report(new(ClientConnectionStage.CheckingModels, "正在读取模型列表"));
            using (var request = Request(HttpMethod.Get, connection.Endpoint.ModelsUri, connection))
            using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                                            .ConfigureAwait(false))
            {
                statusCode = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                    return Result(ClientConnectionOutcome.Failed, HttpFailure(operation, statusCode.Value));
                var json = await ReadBoundedBodyAsync(response.Content, cts.Token).ConfigureAwait(false);
                modelId = ReadModelId(json, connection.ModelId);
                if (modelId.Length == 0)
                    return Result(ClientConnectionOutcome.Failed, "模型列表未返回可用的模型 ID，未发送生成请求。");
            }

            modelsAvailable = true;
            progress?.Report(new(ClientConnectionStage.ModelsAvailable, "模型列表可读", modelId));
            if (!generate)
                return Result(ClientConnectionOutcome.Success, "模型列表可读；可复制连接信息，或手动验证生成。");
            operation = "生成请求";
            using var generation = Request(HttpMethod.Post, connection.Endpoint.ChatCompletionsUri, connection);
            generation.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            generation.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["model"] = modelId,
                ["messages"] = new[] { new { role = "user", content = Prompt } },
                ["max_tokens"] = MaxTokens,
                ["stream"] = true,
            }), Encoding.UTF8, "application/json");
            progress?.Report(new(ClientConnectionStage.WaitingForFirstToken, "正在等待首字", modelId));
            var started = Stopwatch.GetTimestamp();
            using var generated = await Http.SendAsync(generation, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                                            .ConfigureAwait(false);
            statusCode = (int)generated.StatusCode;
            if (!generated.IsSuccessStatusCode)
                return Result(ClientConnectionOutcome.Failed, HttpFailure(operation, statusCode.Value));
            var mediaType = generated.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && !string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                return Result(ClientConnectionOutcome.Failed, "生成接口未返回 SSE 流，未验证流式生成。");

            using var stream = await generated.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var sse = new BoundedSseReader(reader);
            var eventData = new StringBuilder();
            while (true)
            {
                var line = await sse.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is not null)
                {
                    if (line.Length > 0)
                    {
                        if (line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            if (eventData.Length > 0) eventData.Append('\n');
                            eventData.Append(line.AsSpan(5).TrimStart());
                            if (eventData.Length > MaxEventCharacters)
                                return Result(ClientConnectionOutcome.Failed, "生成流单条事件过大，已停止读取。");
                        }
                        continue;
                    }
                }

                if (eventData.Length > 0)
                {
                    var update = ParseEvent(eventData.ToString());
                    eventData.Clear();
                    if (update.Error)
                        return Result(ClientConnectionOutcome.Failed, "生成流返回错误，详情请查看引擎日志。");
                    if (update.HasText && !firstToken)
                    {
                        firstToken = true;
                        firstTokenMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        progress?.Report(new(ClientConnectionStage.FirstTokenReceived, "已收到首字", modelId));
                    }
                    if (update.Completed)
                    {
                        if (!firstToken)
                            return Result(ClientConnectionOutcome.Failed, "生成已结束，但未收到文本或推理内容，未通过自检。", true);
                        progress?.Report(new(ClientConnectionStage.Completed, "生成正常结束", modelId));
                        return Result(ClientConnectionOutcome.Success, "模型列表可读 · 已收到首字 · 生成正常结束", true);
                    }
                }

                if (line is null)
                    return Result(ClientConnectionOutcome.Failed, firstToken
                        ? "已收到首字，但生成流提前断开，未收到结束标记。"
                        : "生成流已关闭，但未收到首字或结束标记。");
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return Result(ClientConnectionOutcome.Cancelled, "已取消" + checkName);
        }
        catch (OperationCanceledException)
        {
            return Result(ClientConnectionOutcome.TimedOut, checkName + "超时，已停止等待。");
        }
        catch (HttpRequestException ex) when (ReadyProbe.IsConnectionRefused(ex))
        {
            return Result(ClientConnectionOutcome.Failed, "连接被拒：服务尚未监听，或引擎仍在加载模型。");
        }
        catch (HttpRequestException)
        {
            return Result(ClientConnectionOutcome.Failed, "连接失败，请确认当前服务端点并查看引擎日志。");
        }
        catch (JsonException)
        {
            return Result(ClientConnectionOutcome.Failed, operation + "返回的 JSON 格式不正确。");
        }
        catch (FormatException)
        {
            return Result(ClientConnectionOutcome.Failed, "连接参数格式不正确，请检查端点与鉴权设置。");
        }
        catch (InvalidDataException)
        {
            return Result(ClientConnectionOutcome.Failed, operation == "模型列表"
                ? "模型列表超过自检读取上限，未发送生成请求。"
                : "生成流超过自检读取上限，已停止读取。");
        }
        catch (IOException) when (cts.IsCancellationRequested)
        {
            return cancel.IsCancellationRequested
                ? Result(ClientConnectionOutcome.Cancelled, "已取消" + checkName)
                : Result(ClientConnectionOutcome.TimedOut, checkName + "超时，已停止等待。");
        }
        catch (IOException)
        {
            return Result(ClientConnectionOutcome.Failed, "连接读取中断，未验证生成正常结束。");
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri uri, ClientConnectionInfo info)
    {
        var request = new HttpRequestMessage(method, uri);
        if (info.HasApiKey) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", info.ApiKey);
        return request;
    }

    private static string HttpFailure(string operation, int code) => code switch
    {
        401 or 403 => operation + $"鉴权失败（HTTP {code}），请核对当前会话密钥。",
        404 => operation + "返回 HTTP 404，请确认服务支持 OpenAI 兼容接口。",
        >= 300 and < 400 => operation + $"返回 HTTP {code} 重定向；自检只访问当前端点，不跟随跳转。",
        >= 500 => operation + $"返回 HTTP {code} 服务端错误，请查看引擎日志。",
        _ => operation + $"被拒绝（HTTP {code}），请查看引擎日志确认接口与参数。",
    };

    private static async Task<string> ReadBoundedBodyAsync(HttpContent content, CancellationToken cancel)
    {
        using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[4096];
        var result = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false)) > 0)
        {
            if (result.Length + read > MaxModelsCharacters) throw new InvalidDataException();
            result.Append(buffer, 0, read);
        }
        return result.ToString();
    }

    private static string ReadModelId(string json, string preferred)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return string.Empty;
        var first = string.Empty;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String) continue;
            var value = id.GetString()?.Trim() ?? string.Empty;
            if (value.Length == 0 || value.Length > 512 || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) continue;
            if (first.Length == 0) first = value;
            if (string.Equals(value, preferred, StringComparison.Ordinal)) return value;
        }
        return first;
    }

    private static (bool HasText, bool Completed, bool Error) ParseEvent(string data)
    {
        if (data.Trim() == "[DONE]") return (false, true, false);
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return (false, false, false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            return (false, false, true);
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array)
            return (false, false, false);
        var hasText = false;
        var completed = false;
        foreach (var choice in choices.EnumerateArray())
        {
            if (choice.ValueKind != JsonValueKind.Object) continue;
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                hasText |= Text(delta, "content") || Text(delta, "reasoning_content");
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
            {
                var reason = finish.GetString();
                if (!string.IsNullOrEmpty(reason) && reason is not "stop" and not "length") return (hasText, false, true);
                completed |= reason is "stop" or "length";
            }
        }
        return (hasText, completed, false);
    }

    private static bool Text(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
           && !string.IsNullOrEmpty(value.GetString());

    // 不先用 ReadLineAsync 分配未知长度的行；行和总读取量都在构造字符串之前检查。
    private sealed class BoundedSseReader
    {
        private readonly StreamReader _reader;
        private readonly char[] _buffer = new char[1024];
        private int _position;
        private int _length;
        private int _total;

        public BoundedSseReader(StreamReader reader) => _reader = reader;

        public async Task<string?> ReadLineAsync(CancellationToken cancel)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_position == _length)
                {
                    _length = await _reader.ReadAsync(_buffer.AsMemory(), cancel).ConfigureAwait(false);
                    _position = 0;
                    _total += _length;
                    if (_total > MaxStreamCharacters) throw new InvalidDataException();
                    if (_length == 0) return line.Length == 0 ? null : line.ToString();
                }
                var newline = Array.IndexOf(_buffer, '\n', _position, _length - _position);
                var count = (newline >= 0 ? newline : _length) - _position;
                if (line.Length + count > MaxEventCharacters) throw new InvalidDataException();
                line.Append(_buffer, _position, count);
                _position += count;
                if (newline < 0) continue;
                _position++;
                if (line.Length > 0 && line[line.Length - 1] == '\r') line.Length--;
                return line.ToString();
            }
        }
    }
}
