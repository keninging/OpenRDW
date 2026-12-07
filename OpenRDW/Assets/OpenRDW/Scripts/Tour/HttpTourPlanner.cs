using System;
using System.Collections;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

public static class HttpTourPlanner
{
    public const string DefaultEndpoint = "http://127.0.0.1:8765/tour/plan";
    public const int DefaultTimeoutSeconds = 65;

    public static IEnumerator Request(string endpoint, TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken = default, int timeoutSeconds = DefaultTimeoutSeconds)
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
        using (var webRequest = new UnityWebRequest(uri, UnityWebRequest.kHttpVerbPOST))
        {
            webRequest.uploadHandler = new UploadHandlerRaw(payload);
            webRequest.downloadHandler = new DownloadHandlerBuffer();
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
                else if (webRequest.result == UnityWebRequest.Result.Success)
                {
                    var plan = ParseJson<TourPlan>(webRequest.downloadHandler.text);
                    onComplete(plan, plan == null ? "The tour planner returned invalid JSON." : null);
                }
                else
                {
                    var reply = ParseJson<ErrorResponse>(webRequest.downloadHandler.text);
                    onComplete(null, string.IsNullOrWhiteSpace(reply?.error) ? webRequest.error : reply.error);
                }
            }
        }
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
}
