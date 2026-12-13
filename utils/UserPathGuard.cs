using dy.net.extension;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace dy.net.utils
{
    /// <summary>用户提交的路径不满足安全要求时抛出，控制器可把消息直接返回给前端。</summary>
    public sealed class UserPathException : ArgumentException
    {
        /// <summary>创建路径校验异常。</summary>
        /// <param name="message">可直接返回给用户的错误消息</param>
        public UserPathException(string message) : base(message) { }
    }

    /// <summary>
    /// 校验接口中用户提交的路径，防止路径穿越、编码绕过、目录前缀伪装和符号链接逃逸。
    /// 飞牛（FPK）环境额外要求路径位于 /volN 存储卷，且位于管理员授权给应用的目录内。
    /// 校验顺序：先规范化，再解析符号链接得到真实路径，最后按完整目录边界判断。
    /// </summary>
    public static class UserPathGuard
    {
        private const string FnAppName = "com.jianzhichu.dysync";
        private const string FnApiSocketPath = "/var/run/trim_open_gateway_apiscope.socket";
        private static readonly Regex VolumePath = new(@"^/vol[0-9]+(/|$)", RegexOptions.Compiled);
        private static readonly TimeSpan RootCacheTtl = TimeSpan.FromSeconds(30);

        private static readonly object RootsLock = new();
        private static List<string> _authorizedRoots = new();
        private static DateTime _rootsExpireAt = DateTime.MinValue;
        // 授权接口是否可用：不可用时只能退化到 /volN 校验，见 EnsureAuthorized。
        private static bool _authorizationApiAvailable;
        private static bool _fallbackWarningLogged;

        private static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static char Separator => Path.DirectorySeparatorChar;

        /// <summary>当前是否运行在飞牛 FPK 环境。</summary>
        public static bool IsFnos
        {
            get
            {
                try
                {
                    if (string.Equals(Appsettings.Get("deploy"), "fn", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // 配置尚未初始化时按环境变量判断。
                }

                return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIM_APPDEST"));
            }
        }

        /// <summary>校验并返回一个可用的绝对目录路径。</summary>
        /// <param name="input">用户提交的路径</param>
        /// <param name="label">用于错误提示的字段名</param>
        /// <param name="mustExist">是否要求目录已存在</param>
        public static string ValidateDirectory(string input, string label, bool mustExist)
        {
            var fullPath = Normalize(input, label);

            if (!IsFnos)
            {
                if (mustExist && !Directory.Exists(fullPath))
                    throw new UserPathException($"{label}不存在或无法访问：{fullPath}");
                return fullPath;
            }

            if (!VolumePath.IsMatch(fullPath))
                throw new UserPathException($"{label}必须位于飞牛存储卷（/vol1/...）下");

            var realPath = RealPath(fullPath, label);
            EnsureAuthorized(realPath, label);

            if (mustExist && !Directory.Exists(realPath))
                throw new UserPathException($"{label}不存在或无法访问：{realPath}");

            return realPath;
        }

        /// <summary>校验并返回一个可用的绝对文件路径（用于读取或删除）。</summary>
        public static string ValidateFile(string input, string label, bool mustExist = true)
        {
            var fullPath = Normalize(input, label);

            if (!IsFnos)
            {
                if (mustExist && !File.Exists(fullPath))
                    throw new UserPathException($"{label}不存在或无法访问：{fullPath}");
                return fullPath;
            }

            if (!VolumePath.IsMatch(fullPath))
                throw new UserPathException($"{label}必须位于飞牛存储卷（/vol1/...）下");

            var realPath = RealPath(fullPath, label);
            EnsureAuthorized(realPath, label);

            if (mustExist && !File.Exists(realPath))
                throw new UserPathException($"{label}不存在或无法访问：{realPath}");

            return realPath;
        }

        /// <summary>
        /// 校验“即将写入的文件”路径：校验父目录的真实路径，并校验文件名本身。
        /// 文件可以尚不存在。
        /// </summary>
        public static string ValidateFilePathForWrite(string input, string label)
        {
            var fullPath = Normalize(input, label);
            var directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrWhiteSpace(directory))
                throw new UserPathException($"{label}缺少父目录");

            var fileName = Path.GetFileName(fullPath);
            ValidateFileName(fileName, label);

            var safeDirectory = ValidateDirectory(directory, label, mustExist: false);
            var combined = Path.Combine(safeDirectory, fileName);

            // 文件名对应的最终节点也可能是符号链接，落到真实路径后再做一次授权校验。
            var realPath = RealPath(combined, label);
            if (IsFnos)
                EnsureAuthorized(realPath, label);
            return realPath;
        }

        /// <summary>校验用户提交的单个文件名/文件夹名，不允许任何路径分隔符。</summary>
        public static string ValidateFileName(string input, string label)
        {
            if (string.IsNullOrWhiteSpace(input))
                throw new UserPathException($"{label}不能为空");

            if (input == "." || input == "..")
                throw new UserPathException($"{label}包含非法名称");

            if (input.IndexOf('\0') >= 0
                || input.IndexOf('/') >= 0
                || input.IndexOf('\\') >= 0
                || input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new UserPathException($"{label}包含非法字符");
            }

            return input;
        }

        /// <summary>把多个扩展存储根目录做安全校验并重新序列化；非飞牛环境保持原值。</summary>
        public static string NormalizeStorageExpansionRoots(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return json;

            if (!IsFnos)
                return json;

            List<string> roots;
            try
            {
                roots = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch (JsonException)
            {
                throw new UserPathException("扩展存储根目录格式不正确");
            }

            var normalized = new List<string>();
            foreach (var root in roots.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var safeRoot = ValidateDirectory(root, "扩展存储根目录", mustExist: false);
                if (!normalized.Any(x => string.Equals(NormalizeSeparators(x), NormalizeSeparators(safeRoot), PathComparison)))
                    normalized.Add(safeRoot);
            }

            return JsonSerializer.Serialize(normalized);
        }

        /// <summary>同步任务使用的宽松版本：丢弃无法通过校验的根目录并记录日志。</summary>
        public static List<string> FilterStorageExpansionRoots(IEnumerable<string> roots)
        {
            var result = new List<string>();
            foreach (var root in roots)
            {
                try
                {
                    var safeRoot = ValidateDirectory(root, "扩展存储根目录", mustExist: false);
                    if (!result.Any(x => string.Equals(NormalizeSeparators(x), NormalizeSeparators(safeRoot), PathComparison)))
                        result.Add(safeRoot);
                }
                catch (UserPathException ex)
                {
                    Serilog.Log.Warning("忽略不合法的扩展存储根目录 {Root}：{Reason}", root, ex.Message);
                }
            }
            return result;
        }

        /// <summary>判断 path 是否位于 root 目录内（按完整目录边界，不按字符串前缀）。</summary>
        public static bool IsUnder(string path, string root)
        {            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
                return false;

            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

            if (string.Equals(fullPath, fullRoot, PathComparison))
                return true;

            if (fullRoot.Length == 0)
                return false;

            var prefix = fullRoot.EndsWith(Separator) ? fullRoot : fullRoot + Separator;
            return fullPath.StartsWith(prefix, PathComparison);
        }

        /// <summary>
        /// 文件（包括符号链接）解析后的真实路径是否仍在指定目录内。
        /// getmp3 这类匿名接口用它阻止“目录内放一个软链指向 /etc”的绕过。
        /// </summary>
        public static bool IsRealFileUnder(string path, string root)
        {
            try
            {
                return IsUnder(RealPath(path, "文件路径"), RealPath(root, "目录路径"));
            }
            catch (UserPathException)
            {
                return false;
            }
        }

        /// <summary>探测路径是否可以通过安全校验，供后台任务跳过脏数据。</summary>
        public static bool TryValidateFile(string input, out string error)
        {
            try
            {
                ValidateFile(input, "文件路径");
                error = null;
                return true;
            }
            catch (UserPathException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string Normalize(string input, string label)
        {
            if (string.IsNullOrWhiteSpace(input))
                throw new UserPathException($"{label}不能为空");

            if (input.IndexOf('\0') >= 0)
                throw new UserPathException($"{label}包含非法字符");

            // 只使用 ASP.NET 已经解码一次的结果，禁止在这里再次解码，避免二次编码绕过。
            if (!Path.IsPathFullyQualified(input))
                throw new UserPathException($"{label}必须是绝对路径");

            try
            {
                // 规范化 '.' 和 '..'；越界部分在这里被消除。
                return Path.GetFullPath(input);
            }
            catch (Exception)
            {
                throw new UserPathException($"{label}格式不正确");
            }
        }

        /// <summary>逐级解析符号链接，返回真实路径；不存在的尾部原样追加。</summary>
        private static string RealPath(string fullPath, string label)
        {
            try
            {
                var root = Path.GetPathRoot(fullPath) ?? Path.DirectorySeparatorChar.ToString();
                if (fullPath.Length <= root.Length)
                    return Path.GetFullPath(fullPath);

                var segments = fullPath.Substring(root.Length)
                    .Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                        StringSplitOptions.RemoveEmptyEntries);

                var current = root;
                for (var i = 0; i < segments.Length; i++)
                {
                    var next = Path.Combine(current, segments[i]);
                    var info = TryGetFileSystemInfo(next);

                    if (info == null)
                    {
                        // 剩余部分尚未创建，拼接后返回；父级真实路径不在这里重复解析。
                        var tail = string.Join(Separator.ToString(), segments.Skip(i));
                        return Path.GetFullPath(Path.Combine(current, tail));
                    }

                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    current = target != null ? Path.GetFullPath(target.FullName) : next;
                }

                return Path.GetFullPath(current);
            }
            catch (UserPathException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new UserPathException($"{label}无法解析，请检查路径或符号链接");
            }
        }

        private static FileSystemInfo TryGetFileSystemInfo(string path)
        {
            try
            {
                var directory = new DirectoryInfo(path);
                if (directory.Exists || directory.LinkTarget != null)
                    return directory;
            }
            catch
            {
                // 交给下面的文件信息再试一次。
            }

            try
            {
                var file = new FileInfo(path);
                if (file.Exists || file.LinkTarget != null)
                    return file;
            }
            catch
            {
                // 路径无效时返回 null，由调用方按“不存在”处理。
            }

            return null;
        }

        /// <summary>
        /// 校验真实路径是否位于管理员授权给应用的目录内。
        /// 若飞牛授权接口不可用（旧系统或本地调试），退化为 /volN + 真实路径校验，并记录一次警告。
        /// </summary>
        private static void EnsureAuthorized(string realPath, string label)
        {
            var roots = GetAuthorizedRoots();
            if (IsUnderAny(realPath, roots))
                return;

            if (_authorizationApiAvailable)
            {
                // 管理员可能刚刚授权，绕过 30 秒缓存再查一次。
                roots = GetAuthorizedRoots(forceRefresh: true);
                if (IsUnderAny(realPath, roots))
                    return;

                throw new UserPathException($"{label}不在应用已授权的目录内，请先在飞牛应用设置中授权该目录");
            }

            LogFallbackWarning();
        }

        private static bool IsUnderAny(string path, IReadOnlyList<string> roots)
        {
            foreach (var root in roots)
            {
                if (IsUnder(path, root))
                    return true;
            }
            return false;
        }

        private static void LogFallbackWarning()
        {
            if (!IsFnos)
                return;

            lock (RootsLock)
            {
                if (_fallbackWarningLogged)
                    return;
                _fallbackWarningLogged = true;
            }

            Serilog.Log.Warning(
                "未能通过 trim.file.getSharedAccessibleFolders 获取飞牛授权目录，当前仅按 /volN 存储卷和真实路径做校验。");
        }

        private static IReadOnlyList<string> GetAuthorizedRoots(bool forceRefresh = false)
        {
            if (!IsFnos)
                return Array.Empty<string>();

            lock (RootsLock)
            {
                if (!forceRefresh && DateTime.UtcNow < _rootsExpireAt)
                    return _authorizedRoots;

                var (paths, available) = FetchAuthorizedRoots();
                _authorizationApiAvailable = available;

                var merged = new SortedSet<string>(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal);

                foreach (var path in paths.Concat(GetAppOwnedRoots()))
                {
                    try
                    {
                        merged.Add(RealPath(path, "授权目录"));
                    }
                    catch (UserPathException)
                    {
                        // 授权目录本身异常时跳过，避免影响其他目录。
                    }
                }

                _authorizedRoots = merged.ToList();
                _rootsExpireAt = DateTime.UtcNow.Add(RootCacheTtl);
                return _authorizedRoots;
            }
        }

        /// <summary>应用自己的数据共享目录始终允许访问（数据库、内置音频和默认导出目录都在这里）。</summary>
        private static IEnumerable<string> GetAppOwnedRoots()
        {
            if (!string.IsNullOrWhiteSpace(ServiceExtension.FnDataFolder))
            {
                string parent = null;
                try
                {
                    parent = Path.GetDirectoryName(Path.GetFullPath(ServiceExtension.FnDataFolder));
                }
                catch
                {
                    // 忽略，下面按空集合处理。
                }

                if (!string.IsNullOrWhiteSpace(parent))
                    yield return parent;
            }
        }

        private static (List<string> Paths, bool ApiAvailable) FetchAuthorizedRoots()
        {
            var token = Environment.GetEnvironmentVariable("TRIM_API_TOKEN");
            if (string.IsNullOrWhiteSpace(token) || !File.Exists(FnApiSocketPath))
                return (new List<string>(), false);

            try
            {
                using var handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (_, cancellationToken) =>
                    {
                        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        try
                        {
                            await socket.ConnectAsync(new UnixDomainSocketEndPoint(FnApiSocketPath), cancellationToken)
                                .ConfigureAwait(false);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch
                        {
                            socket.Dispose();
                            throw;
                        }
                    }
                };

                using var client = new HttpClient(handler)
                {
                    BaseAddress = new Uri("http://localhost"),
                    Timeout = TimeSpan.FromSeconds(2)
                };

                var payload = JsonSerializer.Serialize(new
                {
                    reqId = Guid.NewGuid().ToString("N"),
                    req = "trim.file.getSharedAccessibleFolders",
                    appName = FnAppName,
                    data = new { }
                });

                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trimapp")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var response = client.Send(request);
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                    return (new List<string>(), false);

                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (!root.TryGetProperty("code", out var code)
                    || code.ValueKind != JsonValueKind.Number
                    || code.GetInt32() != 0)
                {
                    return (new List<string>(), false);
                }

                var paths = new List<string>();
                if (root.TryGetProperty("data", out var data)
                    && data.ValueKind == JsonValueKind.Object
                    && data.TryGetProperty("paths", out var pathArray)
                    && pathArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in pathArray.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            paths.Add(item.GetString());
                        }
                    }
                }

                return (paths, true);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "查询飞牛授权目录失败");
                return (new List<string>(), false);
            }
        }

        private static string NormalizeSeparators(string path)
            => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }
}
