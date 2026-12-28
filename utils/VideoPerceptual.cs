using System.Diagnostics;
using System.Globalization;

namespace dy.net.utils
{
    public sealed class PerceptualInfo
    {
        public long DurationMs { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        public string Hash1 { get; set; }

        public string Hash2 { get; set; }

        public string Hash3 { get; set; }
    }

    /// <summary>
    /// 画面相似判定：ffprobe 取时长与分辨率，ffmpeg 抽取三帧（15% / 50% / 85% 时间点，裁掉四周 10% 躲开水印）
    /// 计算 dHash；两张画面汉明距离不超过 10 视为同一帧。ffmpeg 缺失时自动跳过，不影响其它判定层。
    /// </summary>
    public static class VideoPerceptual
    {
        private static readonly object ProbeLock = new();
        private static bool? available;

        public static bool IsAvailable()
        {
            lock (ProbeLock)
            {
                if (available.HasValue)
                {
                    return available.Value;
                }

                available = CanRun(FindTool("ffmpeg")) && CanRun(FindTool("ffprobe"));
                return available.Value;
            }
        }

        private static string FindTool(string name)
        {
            string deploy = null;
            try
            {
                deploy = Appsettings.Get("deploy");
            }
            catch
            {
                // 单元测试等未初始化配置的宿主按默认环境处理
            }

            if (deploy == "fn")
            {
                return "/usr/bin/" + name;
            }

            return OperatingSystem.IsWindows() ? name + ".exe" : name;
        }

        private static bool CanRun(string tool)
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = tool,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                process.StartInfo.ArgumentList.Add("-version");
                process.Start();
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch { }
                    return false;
                }

                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public static PerceptualInfo Inspect(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !IsAvailable())
            {
                return null;
            }

            try
            {
                var text = RunText(FindTool("ffprobe"), new[]
                {
                    "-v", "error", "-select_streams", "v:0",
                    "-show_entries", "format=duration:stream=width,height",
                    "-of", "default=noprint_wrappers=1",
                    path
                }, 30000);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }

                double durationSeconds = 0;
                int width = 0, height = 0;
                foreach (var line in text.Split('\n'))
                {
                    var kv = line.Trim().Split('=', 2);
                    if (kv.Length != 2)
                    {
                        continue;
                    }

                    switch (kv[0].Trim())
                    {
                        case "duration":
                            double.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out durationSeconds);
                            break;
                        case "width":
                            int.TryParse(kv[1].Trim(), out width);
                            break;
                        case "height":
                            int.TryParse(kv[1].Trim(), out height);
                            break;
                    }
                }

                if (durationSeconds <= 0.2)
                {
                    return null;
                }

                var ffmpeg = FindTool("ffmpeg");
                return new PerceptualInfo
                {
                    DurationMs = (long)Math.Round(durationSeconds * 1000),
                    Width = width,
                    Height = height,
                    Hash1 = FrameHash(ffmpeg, path, durationSeconds * 0.15),
                    Hash2 = FrameHash(ffmpeg, path, durationSeconds * 0.5),
                    Hash3 = FrameHash(ffmpeg, path, durationSeconds * 0.85)
                };
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "视频画面特征提取失败：{Path}", path);
                return null;
            }
        }

        private static string FrameHash(string ffmpeg, string path, double atSeconds)
        {
            var bytes = RunBytes(ffmpeg, new[]
            {
                "-v", "error",
                "-ss", atSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", path,
                "-frames:v", "1",
                "-vf", "crop=iw*0.8:ih*0.8:iw*0.1:ih*0.1,scale=9:8:flags=bilinear,format=gray",
                "-f", "rawvideo", "-"
            }, 20000);
            if (bytes == null || bytes.Length < 72)
            {
                return null;
            }

            ulong hash = 0;
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var left = bytes[y * 9 + x];
                    var right = bytes[y * 9 + x + 1];
                    hash <<= 1;
                    if (left > right)
                    {
                        hash |= 1;
                    }
                }
            }

            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        public static int Hamming(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return int.MaxValue;
            }

            if (!ulong.TryParse(a, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var x)
                || !ulong.TryParse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var y))
            {
                return int.MaxValue;
            }

            var v = x ^ y;
            var count = 0;
            while (v != 0)
            {
                v &= v - 1;
                count++;
            }

            return count;
        }

        public static bool AreSimilar(PerceptualInfo a, PerceptualInfo b)
        {
            if (a == null || b == null)
            {
                return false;
            }

            var shorter = Math.Max(1, Math.Min(a.DurationMs, b.DurationMs));
            if (Math.Abs(a.DurationMs - b.DurationMs) > Math.Max(1500, shorter * 0.02))
            {
                return false;
            }

            var hashesA = new[] { a.Hash1, a.Hash2, a.Hash3 };
            var hashesB = new[] { b.Hash1, b.Hash2, b.Hash3 };
            var valid = 0;
            var similar = 0;
            for (var i = 0; i < 3; i++)
            {
                if (string.IsNullOrWhiteSpace(hashesA[i]) || string.IsNullOrWhiteSpace(hashesB[i]))
                {
                    continue;
                }

                valid++;
                if (Hamming(hashesA[i], hashesB[i]) <= 10)
                {
                    similar++;
                }
            }

            if (valid == 0)
            {
                return false;
            }

            return valid >= 2 ? similar >= 2 : similar == valid;
        }

        private static string RunText(string tool, string[] args, int timeoutMs)
        {
            var bytes = RunBytes(tool, args, timeoutMs);
            return bytes == null ? string.Empty : System.Text.Encoding.UTF8.GetString(bytes);
        }

        private static byte[] RunBytes(string tool, string[] args, int timeoutMs)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = tool,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (var arg in args)
            {
                process.StartInfo.ArgumentList.Add(arg);
            }

            process.Start();
            using var buffer = new MemoryStream();
            var copyTask = process.StandardOutput.BaseStream.CopyToAsync(buffer);
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(); } catch { }
                return null;
            }

            try
            {
                copyTask.Wait(3000);
                errorTask.Wait(1000);
            }
            catch
            {
                // 超时或读取失败按无输出处理
            }

            return buffer.ToArray();
        }
    }
}
