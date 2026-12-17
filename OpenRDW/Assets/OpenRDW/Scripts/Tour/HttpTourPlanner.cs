using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

public static class HttpTourPlanner
{
    public const string DefaultEndpoint = "http://127.0.0.1:8765/tour/plan";
    public const int DefaultTimeoutSeconds = 65;
    private const int MaximumReplanBytes = 32 * 1024;
    private const string JsonWhitespace = @"[ \t\r\n]*";
    private const string JsonString = @"""(?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""";
    private const string JsonIdArray = @"\[" + JsonWhitespace + "(?:" + JsonString + JsonWhitespace +
        "(?:," + JsonWhitespace + JsonString + JsonWhitespace + @")*)?\]";
    private const string JsonProperty = JsonString + JsonWhitespace + ":" + JsonWhitespace +
        "(?:" + JsonString + "|" + JsonIdArray + ")" + JsonWhitespace;
    // Json.NET accepts extensions such as trailing commas. Match the JSON grammar for this schema first.
    private static readonly Regex ReplanJson = new Regex(@"\A" + JsonWhitespace + @"\{" + JsonWhitespace +
        JsonProperty + "," + JsonWhitespace + JsonProperty + "," + JsonWhitespace + JsonProperty +
        @"\}" + JsonWhitespace + @"\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly string GuidanceProperty = JsonString + JsonWhitespace + ":" + JsonWhitespace +
        "(?:" + JsonString + "|-?(?:0|[1-9][0-9]*))" + JsonWhitespace;
    private static readonly Regex GuidanceJson = new Regex(@"\A" + JsonWhitespace + @"\{" + JsonWhitespace +
        GuidanceProperty + "," + JsonWhitespace + GuidanceProperty + "," + JsonWhitespace + GuidanceProperty +
        "," + JsonWhitespace + GuidanceProperty + "," + JsonWhitespace + GuidanceProperty + "," +
        JsonWhitespace + GuidanceProperty + @"\}" + JsonWhitespace + @"\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex OursGuidanceJson = new Regex(@"\A" + JsonWhitespace + @"\{" + JsonWhitespace +
        GuidanceProperty + "," + JsonWhitespace + GuidanceProperty + "," + JsonWhitespace + GuidanceProperty +
        "," + JsonWhitespace + GuidanceProperty + "," + JsonWhitespace + GuidanceProperty + "," +
        JsonWhitespace + GuidanceProperty + "," + JsonWhitespace + GuidanceProperty + "," +
        JsonWhitespace + GuidanceProperty + @"\}" + JsonWhitespace + @"\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IEnumerator Request(string endpoint, TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken = default, int timeoutSeconds = DefaultTimeoutSeconds,
        Action<int> recordRequestBytes = null) =>
        RequestPlan(endpoint, request, onComplete, cancellationToken, timeoutSeconds, false, recordRequestBytes);

    public static IEnumerator RequestReplan(string planEndpoint, TourReplanRequest request,
        Action<TourPlan, string> onComplete, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultTimeoutSeconds)
    {
        if (cancellationToken.IsCancellationRequested)
            yield break;
        if (!TryGetReplanEndpoint(planEndpoint, out string endpoint))
        {
            onComplete(null, "The planner URL must end in /plan or /replan and use HTTP or HTTPS.");
            yield break;
        }

        yield return RequestPlan(endpoint, request, onComplete, cancellationToken, timeoutSeconds, true, null);
    }

    public static IEnumerator RequestGuidance(string planEndpoint, TourGuidanceRequest request,
        Action<TourGuidanceResponse, string> onComplete, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultTimeoutSeconds)
    {
        if (cancellationToken.IsCancellationRequested)
            yield break;
        if (!TryGetEndpoint(planEndpoint, "guidance", out string endpoint))
        {
            onComplete(null, "The planner URL must end in /plan or /guidance and use HTTP or HTTPS.");
            yield break;
        }

        if (request == null)
        {
            onComplete(null, "The guidance request is missing.");
            yield break;
        }

        int requestTimeout = timeoutSeconds > 0 ? timeoutSeconds : DefaultTimeoutSeconds;
        byte[] payload = Encoding.UTF8.GetBytes(SerializeGuidance(request));
        string sizeError = RequestSizeError("GUIDANCE", 256, payload.Length);
        if (sizeError != null)
        {
            onComplete(null, sizeError);
            yield break;
        }

        using (var webRequest = new UnityWebRequest(endpoint, UnityWebRequest.kHttpVerbPOST))
        {
            webRequest.uploadHandler = new UploadHandlerRaw(payload);
            var bounded = new BoundedDownloadHandler();
            webRequest.downloadHandler = bounded;
            webRequest.timeout = requestTimeout;
            webRequest.redirectLimit = 0;
            webRequest.SetRequestHeader("Content-Type", "application/json; charset=utf-8");

            var operation = StartRequest(webRequest, out var startError);
            if (operation == null)
            {
                onComplete(null, startError);
                yield break;
            }

            using (cancellationToken.Register(webRequest.Abort))
            {
                var deadline = Time.realtimeSinceStartupAsDouble + requestTimeout;
                while (!operation.isDone && !cancellationToken.IsCancellationRequested &&
                       Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;

                if (cancellationToken.IsCancellationRequested)
                    yield break;

                if (!operation.isDone)
                {
                    webRequest.Abort();
                    onComplete(null, $"The tour guidance request timed out after {requestTimeout} seconds.");
                }
                else if (bounded.OverLimit)
                {
                    onComplete(null, "The tour guidance response is too large.");
                }
                else if (webRequest.result == UnityWebRequest.Result.Success)
                {
                    TourGuidanceResponse response = ParseGuidance(bounded.ReadText(), request.schemaVersion);
                    onComplete(response, response == null ? "The guidance service returned an invalid response." : null);
                }
                else
                {
                    var error = ParseJson<ErrorResponse>(bounded.ReadText());
                    onComplete(null, string.IsNullOrWhiteSpace(error?.error) ? webRequest.error : error.error);
                }
            }
        }
    }

    internal static string SerializePlanRequest(TourPlanRequest task, TourReplanRequest replan = null)
    {
        var indices = task.pois.Select((poi, index) => (poi.id, index))
            .ToDictionary(item => item.id, item => item.index, StringComparer.Ordinal);
        var seconds = new float?[indices.Count + 1, indices.Count];
        foreach (var edge in task.routes)
        {
            int row = edge.from == TourMap.EntranceId ? 0 : 1 + indices[edge.from];
            seconds[row, indices[edge.to]] = edge.estimatedSeconds;
        }
        var graph = JObject.FromObject(new
        {
            graphFormat = "tour-matrix.v1", task.intent, task.timeLimitEnabled, task.timeBudgetSeconds, task.firstPoiId,
            task.requiredPoiIds, pois = task.pois.Select(p => new { p.id, p.name, p.description, p.tags }),
            travelSeconds = seconds
        });
        if (replan == null) return graph.ToString(Formatting.None);
        var wire = JObject.FromObject(replan);
        wire["task"] = graph;
        return wire.ToString(Formatting.None);
    }

    private static string RequestSizeError(string role, int defaultKiB, int bytes)
    {
        string name = $"TOUR_{role}_MAX_KIB";
        string configured = Environment.GetEnvironmentVariable(name);
        int kib = defaultKiB;
        if (configured != null && (!int.TryParse(configured, out kib) || kib < 1 || kib > 4096))
            return $"{name} must be between 1 and 4096.";
        return bytes > kib * 1024 ? $"{role} request is {bytes} bytes and exceeds the {kib} KiB limit." : null;
    }

    private static IEnumerator RequestPlan(string endpoint, object request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken, int timeoutSeconds, bool replan, Action<int> recordRequestBytes)
    {
        if (cancellationToken.IsCancellationRequested)
            yield break;

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            onComplete(null, "The tour planner endpoint must be an HTTP or HTTPS URL.");
            yield break;
        }

        int requestTimeout = timeoutSeconds > 0 ? timeoutSeconds : DefaultTimeoutSeconds;
        var update = request as TourReplanRequest;
        var payload = Encoding.UTF8.GetBytes(SerializePlanRequest(update?.task ?? (TourPlanRequest)request, update));
        recordRequestBytes?.Invoke(payload.Length);
        string sizeError = replan ? RequestSizeError("REPLAN", 192, payload.Length) :
            RequestSizeError("PLAN", 128, payload.Length);
        if (sizeError != null)
        {
            onComplete(null, sizeError);
            yield break;
        }

        using (var webRequest = new UnityWebRequest(uri, UnityWebRequest.kHttpVerbPOST))
        {
            webRequest.uploadHandler = new UploadHandlerRaw(payload);
            var bounded = replan ? new BoundedDownloadHandler() : null;
            webRequest.downloadHandler = (DownloadHandler)bounded ?? new DownloadHandlerBuffer();
            webRequest.timeout = requestTimeout;
            webRequest.redirectLimit = 0;
            webRequest.SetRequestHeader("Content-Type", "application/json; charset=utf-8");

            var operation = StartRequest(webRequest, out var startError);
            if (operation == null)
            {
                onComplete(null, startError);
                yield break;
            }

            // The coordinator owns cancellation and calls Cancel from the Unity thread.
            using (cancellationToken.Register(webRequest.Abort))
            {
                var deadline = Time.realtimeSinceStartupAsDouble + requestTimeout;
                while (!operation.isDone && !cancellationToken.IsCancellationRequested &&
                       Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;

                if (cancellationToken.IsCancellationRequested)
                    yield break;

                if (!operation.isDone)
                {
                    webRequest.Abort();
                    onComplete(null, $"The tour planner timed out after {requestTimeout} seconds.");
                }
                else if (bounded?.OverLimit == true)
                {
                    onComplete(null, "The tour replan response is too large.");
                }
                else if (webRequest.result == UnityWebRequest.Result.Success)
                {
                    string reply = bounded == null ? webRequest.downloadHandler.text : bounded.ReadText();
                    var plan = replan ? ParseReplan(reply) : ParseJson<TourPlan>(reply);
                    if (plan != null)
                        plan.ModelSource = Uri.UnescapeDataString(webRequest.GetResponseHeader("X-Tour-Model-Source") ?? "http");
                    string invalid = replan ? "The tour planner returned an invalid replan response." :
                        "The tour planner returned invalid JSON.";
                    onComplete(plan, plan == null ? invalid : null);
                }
                else
                {
                    string errorBody = bounded == null ? webRequest.downloadHandler.text : bounded.ReadText();
                    var reply = ParseJson<ErrorResponse>(errorBody);
                    onComplete(null, string.IsNullOrWhiteSpace(reply?.error) ? webRequest.error : reply.error);
                }
            }
        }
    }

    private static bool TryGetReplanEndpoint(string planEndpoint, out string endpoint)
    {
        endpoint = null;
        if (!Uri.TryCreate(planEndpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/plan", StringComparison.Ordinal))
            path = path.Substring(0, path.Length - "plan".Length) + "replan";
        else if (!path.EndsWith("/replan", StringComparison.Ordinal))
            return false;

        endpoint = new UriBuilder(uri) { Path = path }.Uri.AbsoluteUri;
        return true;
    }

    private static bool TryGetEndpoint(string planEndpoint, string endpointName, out string endpoint)
    {
        endpoint = null;
        if (!Uri.TryCreate(planEndpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/plan", StringComparison.Ordinal))
            path = path.Substring(0, path.Length - "plan".Length) + endpointName;
        else if (!path.EndsWith("/" + endpointName, StringComparison.Ordinal))
            return false;

        endpoint = new UriBuilder(uri) { Path = path }.Uri.AbsoluteUri;
        return true;
    }

    internal static string SerializeGuidance(TourGuidanceRequest request)
    {
        if (!TourGuidanceSchema.IsJoint(request.schemaVersion))
            return JsonConvert.SerializeObject(request);

        var state = request.state;
        var wire = JObject.FromObject(new
        {
            request.schemaVersion, request.sessionId, request.decisionId, request.stateVersion, request.reason,
            semanticPlan = request.task,
            state = new
            {
                motionMode = request.runtime.MotionModel == RDWMotionModel.HmdWaypoint ? "HMD" :
                    request.runtime.MotionModel == RDWMotionModel.KeyboardWaypoint ? "Keyboard" : "AutoPilot",
                motionModel = RDWMotionModelIds.ToId(request.runtime.MotionModel),
                state.coordinateFrames, state.virtualPositionMeters, state.virtualHeadingDegrees,
                state.physicalPositionMeters, state.physicalHeadingDegrees, state.speedMetersPerSecond,
                state.moving, state.inReset, state.resetJustEnded, state.resetEventVersion, state.clearanceMeters
            },
            candidates = request.candidates.Select(candidate => new
            {
                candidate.id, candidate.nextPoiId, candidate.name, candidate.description, candidate.reachable,
                candidate.required, candidate.visitOrder,
                affordance = new { candidate.routeLengthMeters, candidate.estimatedTravelSeconds, candidate.turnAngleDegrees },
                candidate.prediction
            })
        });
        if (request.schemaVersion == TourGuidanceSchema.OursVersion)
        {
            wire["context"] = JObject.FromObject(request.context);
            for (int i = 0; i < request.candidates.Length; i++)
                wire["candidates"][i]["evaluation"] = JObject.FromObject(request.candidates[i].evaluation);
        }
        return wire.ToString(Formatting.None);
    }

    internal static TourGuidanceResponse ParseGuidance(string json, string schemaVersion = TourGuidanceSchema.Version)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumReplanBytes)
            return null;

        try
        {
            bool ours = schemaVersion == TourGuidanceSchema.OursVersion;
            if (!(ours ? OursGuidanceJson : GuidanceJson).IsMatch(json))
                return null;

            using (var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 3
            })
            {
                var data = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if (reader.Read() || data.Count != (ours ? 8 : 6) ||
                    data["schemaVersion"]?.Type != JTokenType.String ||
                    data["sessionId"]?.Type != JTokenType.String ||
                    data["decisionId"]?.Type != JTokenType.Integer ||
                    data["stateVersion"]?.Type != JTokenType.Integer ||
                    data["selectedCandidateId"]?.Type != JTokenType.String ||
                    data["modelSource"]?.Type != JTokenType.String)
                    return null;

                long decision = (long)data["decisionId"];
                long version = (long)data["stateVersion"];
                string sessionId = (string)data["sessionId"];
                string candidateId = (string)data["selectedCandidateId"];
                string modelSource = (string)data["modelSource"];
                if (decision < 1 || decision > int.MaxValue || version < 0 || version > int.MaxValue ||
                    string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 64 ||
                    string.IsNullOrWhiteSpace(candidateId) || candidateId.Length > 160 ||
                    string.IsNullOrWhiteSpace(modelSource) || modelSource.Length > 64 ||
                    !string.Equals((string)data["schemaVersion"], schemaVersion, StringComparison.Ordinal))
                    return null;

                if (ours && (data["nextPoiId"]?.Type != JTokenType.String ||
                    data["semanticGuidance"]?.Type != JTokenType.String ||
                    string.IsNullOrWhiteSpace((string)data["nextPoiId"]) ||
                    ((string)data["nextPoiId"]).Length > 128 ||
                    !OursGuidance.IsValidText((string)data["semanticGuidance"])))
                    return null;
                return new TourGuidanceResponse
                {
                    nextPoiId = ours ? (string)data["nextPoiId"] : null,
                    semanticGuidance = ours ? (string)data["semanticGuidance"] : null,
                    schemaVersion = schemaVersion,
                    sessionId = sessionId,
                    decisionId = (int)decision,
                    stateVersion = (int)version,
                    selectedCandidateId = candidateId,
                    modelSource = modelSource
                };
            }
        }
        catch (Exception error) when (error is JsonException || error is RegexMatchTimeoutException ||
                                      error is InvalidCastException || error is OverflowException)
        {
            return null;
        }
    }

    internal static TourPlan ParseReplan(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumReplanBytes)
            return null;

        try
        {
            if (!ReplanJson.IsMatch(json))
                return null;

            using (var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 4
            })
            {
                var data = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if (reader.Read() || data.Count != 3 || data["theme"]?.Type != JTokenType.String)
                    return null;

                string theme = (string)data["theme"];
                if (string.IsNullOrWhiteSpace(theme) || theme.Length > TourReplanning.MaximumThemeLength ||
                    !TryReadPoiIds(data["selectedOptionalPoiIds"], out var optional) ||
                    !TryReadPoiIds(data["visitOrder"], out var order))
                    return null;

                return new TourPlan { theme = theme, selectedOptionalPoiIds = optional, visitOrder = order };
            }
        }
        catch (Exception error) when (error is JsonException || error is RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static bool TryReadPoiIds(JToken value, out string[] ids)
    {
        ids = null;
        if (!(value is JArray array) || array.Count > TourReplanning.MaximumPoiCount)
            return false;

        ids = new string[array.Count];
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < array.Count; index++)
        {
            if (array[index].Type != JTokenType.String)
                return false;
            string id = (string)array[index];
            if (string.IsNullOrWhiteSpace(id) || id.Length > TourReplanning.MaximumPoiIdLength || !seen.Add(id))
                return false;
            ids[index] = id;
        }
        return true;
    }

    private static UnityWebRequestAsyncOperation StartRequest(UnityWebRequest request, out string error)
    {
        try
        {
            error = null;
            return request.SendWebRequest();
        }
        catch (InvalidOperationException exception)
        {
            error = exception.Message;
            return null;
        }
    }

    private static T ParseJson<T>(string json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonUtility.FromJson<T>(json);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [Serializable]
    private sealed class ErrorResponse
    {
        public string error = null;
    }

    private sealed class BoundedDownloadHandler : DownloadHandlerScript
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly byte[] body = new byte[MaximumReplanBytes];
        private int length;

        public bool OverLimit { get; private set; }

        public BoundedDownloadHandler() : base(new byte[4096])
        {
        }

        protected override bool ReceiveData(byte[] data, int dataLength)
        {
            if (dataLength > body.Length - length)
            {
                OverLimit = true;
                return false;
            }
            if (dataLength > 0)
            {
                Buffer.BlockCopy(data, 0, body, length, dataLength);
                length += dataLength;
            }
            return true;
        }

        public string ReadText()
        {
            try
            {
                return StrictUtf8.GetString(body, 0, length);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }
    }
}
