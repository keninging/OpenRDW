using System;
using System.Collections;
using System.IO;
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

    public static IEnumerator Request(string endpoint, TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken = default, int timeoutSeconds = DefaultTimeoutSeconds) =>
        RequestPlan(endpoint, request, onComplete, cancellationToken, timeoutSeconds, false);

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

        yield return RequestPlan(endpoint, request, onComplete, cancellationToken, timeoutSeconds, true);
    }

    private static IEnumerator RequestPlan(string endpoint, object request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken, int timeoutSeconds, bool replan)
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
        var payload = Encoding.UTF8.GetBytes(JsonUtility.ToJson(request));
        if (replan && payload.Length > MaximumReplanBytes)
        {
            onComplete(null, "The tour replan request is too large.");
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
