using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace dy.net.service
{
    /// <summary>
    /// 后台任务结果统一按 camelCase 序列化，与接口返回保持一致，前端解析结果时字段名不用区分大小写。
    /// </summary>
    public static class LibraryTaskJson
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
        };

        public static string Serialize(object value)
        {
            return JsonConvert.SerializeObject(value, Settings);
        }
    }
}
