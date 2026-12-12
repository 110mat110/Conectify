using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Conectify.Shared.Library;

public static class Tracing
{
    // One source for the whole process: an ActivitySource registers itself globally and lives until disposed,
    // so a new one per call would leak.
    private static readonly ActivitySource Source = new("CustomTracing");

    private static ActivityContext GetParentContext(Guid traceId)
    {
        string traceIdHex = traceId.ToString("N");
        ActivitySpanId spanId = ActivitySpanId.CreateRandom();
        string traceparent = $"00-{traceIdHex}-{spanId}-01";

        var parentContext = Activity.Current?.Context ?? default;
        if (Activity.Current?.Context.TraceId.ToHexString() != traceIdHex)
        {
            parentContext = ActivityContext.Parse(traceparent, "");
        }
        return parentContext;
    }

    private static Activity? StartActivity(Guid traceId, string activityName)
    {
        traceId = traceId == Guid.Empty ? Guid.NewGuid() : traceId;
        return Source.StartActivity(activityName, ActivityKind.Internal, GetParentContext(traceId))?.SetTag("custom.deviceId", traceId);
    }

    public static void Trace(Action task, Guid traceId, string activityName)
    {
        using var activity = StartActivity(traceId, activityName);
        task.Invoke();
    }

    public static T Trace<T>(Func<T> task, Guid traceId, string activityName)
    {
        using var activity = StartActivity(traceId, activityName);
        return task.Invoke();
    }

    // The activity covers the whole asynchronous work, not just the part before its first await.
    public static async Task Trace(Func<Task> task, Guid traceId, string activityName)
    {
        using var activity = StartActivity(traceId, activityName);
        await task.Invoke();
    }

    public static async Task<T> Trace<T>(Func<Task<T>> task, Guid traceId, string activityName)
    {
        using var activity = StartActivity(traceId, activityName);
        return await task.Invoke();
    }
}
