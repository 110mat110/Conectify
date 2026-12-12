namespace Conectify.Shared.Library.Classes;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

public interface ISerializable
{
    string ToJson();
}

public class Serializable : ISerializable
{
    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver()
    };

    // The JSON goes out exactly as serialized. Backslashes used to be stripped from it, which took the
    // escaping with them - a value with a quote or a backslash in it turned into JSON nobody could read,
    // and "\n" into a plain "n".
    public string ToJson() => JsonConvert.SerializeObject(this, SerializerSettings);

    public override string ToString()
    {
        return ToJson();
    }

}
