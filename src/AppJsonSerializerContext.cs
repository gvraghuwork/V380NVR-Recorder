using System.Text.Json.Serialization;

namespace V380NVRRecorder.src
{
    [JsonSerializable(typeof(DispatchRequest))]
    [JsonSerializable(typeof(DispatchResult))]
    [JsonSerializable(typeof(StatusResponse))]
    internal partial class AppJsonSerializerContext : JsonSerializerContext
    {
    }
}