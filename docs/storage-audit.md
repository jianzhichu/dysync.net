# 手动存储对账接口

`GET /api/config/storage/audit?sampleLimit=20`

此只读接口无需 token。只读取数据库及文件元数据，不改作品数据、不删除文件、不读取媒体内容做哈希；请求期间使用独立临时 SQLite 索引，结束或取消后清理，不增加业务表。一次仅允许一个对账请求。

```bash
curl --fail-with-body --max-time 1800 \
  'http://192.168.2.88:10101/api/config/storage/audit?sampleLimit=20' \
  -o storage-audit.json
```

默认核对全部可见的媒体存储目录，以及 Docker 的 `/app/db`、`/app/logs`、`/app/mp3`、`/app/mp3_0` 应用数据挂载。不会自动扫描宿主机未挂载进容器的文件。`roots` 分别返回各根目录的大小和分类，可以区分 `/app/collect`、`/app/col2`、历史目录、其他存储卷与音频导出目录。

可用 `root` 限定单个已配置目录或其子目录，例如：

```text
GET /api/config/storage/audit?root=/app/collect&sampleLimit=50
```

Docker 使用容器内路径。`sampleLimit` 为每类最大文件的明细数量，范围 0～100；0 仅返回汇总。接口同步返回，数据量大时等待完成，客户端取消会停止后续扫描。不要求停止同步；为得到更稳定的对账结果，可在同步停止时调用。

返回标准 `{ "code": 0, "data": { ... } }`，大小的 `bytes` 字段均为字节，`giB` 按 1024³ 换算。

| 字段 | 含义 |
| --- | --- |
| `databaseWorkBytes` / `databaseWorkGiB` | 全部数据库作品的 FileSize 合计，对应看板作品大小的来源，始终是全库范围 |
| `directoryBytes` / `directoryGiB` | 本次目录中全部已统计文件的长度合计，包含隐藏文件、头像、NFO、应用数据 |
| `workUniqueBytes` | 当前数据库作品引用到的实际文件大小，去掉相同路径和挂载别名重复计数 |
| `workReferenceBytes` | 实际文件按作品引用次数累计的大小，与作品大小合计采用相近口径 |
| `repeatedWorkReferenceBytes` | 多条作品重复引用同一文件而多计入的大小，不代表存在可删除的物理副本 |
| `nonWorkBytes` | 全部目录文件中，未计入作品引用的文件大小，分类查看 `categories` |
| `directoryMinusWorkReferenceBytes` | 同一扫描范围内，目录大小减去作品引用实际大小的差额 |
| `directoryMinusDatabaseWorkBytes` | 目录大小减去全库已存大小；子目录或其他卷范围不一致时不能据此认定统计错误 |
| `outsideScopeWorkReferences` | 位于本次扫描范围之外的作品路径引用数 |
| `missingWorkReferences` / `missingWorkSamples` | 范围内未找到实际文件的作品引用数量及部分路径；访问错误和符号链接跳过也可能造成未找到 |
| `roots` | 各扫描根目录的大小、作品引用大小及分类统计 |
| `categories` | 互不重复的分类大小及每类 `largestFiles` 最大文件明细 |
| `skippedMountAliases` / `skippedSymlinks` | 重复挂载入口及符号链接跳过数 |
| `complete` / `errors` / `errorSamples` | 是否无报错完成，以及读取或解析异常，异常时统计可能不完整 |

分类如下：

| `category` | 含义 |
| --- | --- |
| `referenced_work` | 已被作品文件清单、主文件或动态分片引用的实际文件 |
| `unreferenced_media` | 未被当前数据库路径引用的视频或音频 |
| `actor_avatar` | `.actors`、`.avatars`、`author` 目录中的图片或文件 |
| `nfo` | NFO 刮削文件 |
| `cover_image` | 未计入作品大小的 poster、fanart 图片 |
| `other_image` | 其他未计入作品大小的图片 |
| `application_data` | 按目录、扩展名归类的数据库、日志等应用数据 |
| `spare_music` | `mp3`、`mp3_0` 目录中未计入作品大小的备用音乐 |
| `other_database_reference` | 音频导出等其他数据库引用的文件 |
| `other_file` | 其他文件 |

分类以当前数据库引用为优先，其余根据目录、扩展名识别，不读取文件内容。旧数据库未保存到文件清单中的原图、音乐也会落在未引用或附属分类，未引用不等于可以删除。

对账恒等式：

```text
directoryBytes = workUniqueBytes + nonWorkBytes
workReferenceBytes = workUniqueBytes + repeatedWorkReferenceBytes
directoryMinusWorkReferenceBytes = nonWorkBytes - repeatedWorkReferenceBytes
```

挂载别名按底层挂载标识去重，计入首次遇到的根目录，其他别名根目录可能显示 0。硬链接不同入口仍按路径计算，返回结果表示文件长度合计，不表示物理分配空间。扫描期间发生文件或数据库变化可能影响结果，此接口不创建全局快照。
