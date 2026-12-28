namespace dy.net.utils
{
    /// <summary>
    /// 库管理文件操作：跨卷目录移动（复制后删除）、目录可写校验、.nomedia 写入。
    /// </summary>
    public static class LibraryFileOps
    {
        /// <summary>
        /// 移动目录。同一卷直接 Move；跨卷（或 NTFS 挂载）Directory.Move 失败时降级为复制后删除。
        /// </summary>
        public static void MoveDirectory(string source, string dest)
        {
            if (!Directory.Exists(source))
            {
                throw new DirectoryNotFoundException("源目录不存在：" + source);
            }

            var parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            if (Directory.Exists(dest))
            {
                throw new IOException("目标目录已存在：" + dest);
            }

            try
            {
                Directory.Move(source, dest);
            }
            catch (IOException)
            {
                CopyDirectory(source, dest);
                Directory.Delete(source, true);
            }
            catch (UnauthorizedAccessException)
            {
                CopyDirectory(source, dest);
                Directory.Delete(source, true);
            }
        }

        public static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(source, dir);
                Directory.CreateDirectory(Path.Combine(dest, rel));
            }

            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(source, file);
                var target = Path.Combine(dest, rel);
                var targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                }

                File.Copy(file, target, false);
            }
        }

        public static bool ValidateWritable(string path, out string message)
        {
            message = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
            {
                message = "目录不能为空";
                return false;
            }

            if (!Directory.Exists(path))
            {
                message = "目录不存在，请检查 docker compose 是否已映射并创建该目录：" + path;
                return false;
            }

            var probe = Path.Combine(path, ".dysync_write_probe_" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch (Exception ex)
            {
                message = "目录不可写：" + path + "（" + ex.Message + "）";
                return false;
            }
        }

        public static void EnsureNomedia(string dir)
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var file = Path.Combine(dir, ".nomedia");
                if (!File.Exists(file))
                {
                    File.WriteAllText(file, string.Empty);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "写入 .nomedia 失败：{Dir}", dir);
            }
        }
    }
}
