# 视频管理

入口：左侧菜单「视频管理」。定位是把库的盘点和治理从同步中拆出来：同步负责往库里搬，视频管理负责盘清库、整理目录、清理重复和体检。核心原则：

- 先出清单再执行，预览只读，不改文件与数据库。
- 删除不物理删，作品目录移到保存根目录下的 `.library_recycle/批次号`（带 `.nomedia`，媒体库不扫描）。
- 每个写操作都写 `dy_library_operation`，记录批次号、改前改后路径，可按批次回滚。
- 任何整理、清理、改名等写操作执行前自动等待同步类定时任务结束，并先把 SQLite 数据库备份到 `db/backup/`（保留最近三份）。
- 规则与模板变化必须走「预览 → 执行 → 回滚」；抖音数据变化只生成提醒，不自动改磁盘。

## 页签与入口

页面顶部是统计卡片、只读规则摘要条（存储根、目录结构、文件夹模板、文件名模板、备注名命名）和「修改」跳转，规则统一在「系统配置」维护：

- 存储位置：统一下载根开关与路径、目录结构（作者 / 发布年月 / 平铺）、自定义文件夹优先级、回收站目录。
- 命名规则：系统文件命名模板（沿用 AppConfig `FullFollowedTitleTemplate` + 分隔符）、作品文件夹模板、备注名优先、作者抖音改名处理策略。
- 抖音授权页的收藏 / 喜欢 / 关注三个目录在启用统一根后置灰并提示，合集、短剧目录不受影响。

六个页签：

1. **视频列表**：关键词（标题 / 作者 / 备注名 / 作品 ID）、来源、发布起止、只看缺失、排序（发布时间 / 大小 / 标题，升降序）；表格与视频墙两种视图，支持多选与全选本页，批量删除到回收站。点击标题或卡片打开播放器。
2. **整理迁移**：作者改名（多选 / 一键全部统一）、目标结构（仅本次生效）、文件夹模板只读 + 跳转、文件命名「沿用系统命名规则」开关或自定义模板、预览 / 执行 / 回滚、启用统一根后的历史迁移后台任务。
3. **清理删除**：重复清理（三条判定层、可暂停/继续/停止、相似判定默认不勾选、停止保留部分结果）与缺失文件清理。
4. **回收站**：恢复、按批次筛选、一键匹配恢复。
5. **视频体检**：一键只读体检报告，每项带修复入口。
6. **后台任务**：最近任务列表，运行中可暂停 / 继续 / 停止，完成后可查看结果。

播放器：复用「视频流」的 `FeedPlayer` 与 `/api/video/play/{id}`、`/api/video/cover/{id}`，支持上一条 / 下一条、自动播下一条、倍速（1x / 1.5x / 2x / 0.75x）、静音，默认自动连播、1x、静音，偏好保存到服务端（`POST /api/library/playback`）。

首次从老版本升级后登录，会弹一次引导：备份与等待说明 → 视频体检 → 推荐文件夹模板 → 下载设置已迁移说明，完成标记存 `LibrarySetting.GuideVersion`。

## 一、作者改名

归属只认作者 ID（`AuthorId`，抖音 uid），昵称只是显示快照；同一 `AuthorId` 对应多个 `Author` 时，最近同步的名字为当前名，其余为曾用名。支持单选、多选与一键全部统一，执行三件事：

1. 回写该作者全部作品记录的 `Author`。
2. 同步更新关注列表里的昵称。
3. 把作者目录改成新名字并同步更新作品路径、封面、文件清单等；只改作者目录，不改作品文件夹名。

自定义作者目录（目录名与昵称不一致）会跳过并标注原因。

## 二、命名规则、文件夹模板与备注名

- 占位符：`{author}` `{remark}` `{title}` `{id}` `{date}`（yyyy-MM-dd）`{year}` `{month}` `{resolution}`，并兼容系统旧占位符 `{Author}` `{VideoTitle}` `{ReleaseTime}`（yyyyMMdd）`{Resolution}` `{Id}`。
- 作品文件夹模板默认 `{title}` 保持现状，一键推荐 `{date}-{author}-{title}`（发布时间-作者-标题）。名称清洗非法字符、连续重复分隔符折叠（例如 `++` 折叠为 `+`）、去首尾分隔符，按 UTF-8 100 字节封顶，超长优先压缩 `{title}` 段。
- 同名冲突不跳过：目标目录已存在或本轮已有其他作品占用时自动追加 `_作品ID` 后缀；文件名冲突同理。
- 文件命名模板沿用「系统配置 > 命名规则」里的标题模板与分隔符；整理时勾选「沿用系统命名规则」即套用。`VideoTitleGenerator` 与 `LibraryTemplate` 共用同一套分隔符折叠规则。
- 备注名优先级：手工备注（`dy_follow_remark`）> 抖音备注（关注列表接口 `remark_name`，同步到 `DouyinFollowed.DouyinRemarkName`，不改写抖音昵称）> 抖音昵称。展示、搜索与命名统一使用「有效名称」。
- 在关注列表保存手工备注名后，若该作者有历史视频，会弹出「该作者有 N 条历史视频，是否按新名称整理？」并跳到整理迁移（仅该作者）。
- 作者在抖音改名后的处理策略（默认仅提醒）：
  - `notify`：只生成作者改名待确认记录，不动任何数据。
  - `auto_name`：关注同步后自动把库内该作者的 `Author` 统一为最新昵称（仅数据库，不动磁盘）。
  - `auto_organize`：自动改名并整理磁盘（默认关闭，谨慎开启）。

## 三、整理计划

- 支持范围：收藏、喜欢、关注三类；合集、短剧、自定义收藏夹不参与。
- 目录层级：作者 / 发布年月（`yyyy-MM`）/ 平铺；统一下载根开启时目标固定为统一根。
- 预览列出每条旧目录、新目录、新文件名与状态（可执行 / 无需调整 / 跳过及原因）。
- 执行逐条处理：先搬目录，再改文件名（配套 NFO、封面等同步改基名），再更新数据库路径；失败会把文件改回原处并记录原因。
- 历史迁移到统一根是后台任务（`tasks/migrate`），同样套用当前文件夹模板与系统文件名模板。

## 四、清理删除与回收站

### 重复清理
1. 同一作品 ID 多条记录（查库，秒级）。
2. 不同作品但文件内容完全一致（按大小分组后计算 SHA-256，缓存 `dy_library_hash`）。
3. 可选画面相似判定：ffprobe 时长 + ffmpeg 抽帧 dHash，至少两帧汉明距离不超过 10 视为疑似同源；缓存 `dy_library_perceptual`；ffmpeg 不可用时自动降级。该选项默认不勾选。

每一组给出推荐保留项，可手动改。清理：目录移到回收站 → 删除记录 → 写 `dy_library_tombstone` 抑制（避免下次同步重新下载，只拦截被清理的这一条收录）→ 留快照可恢复。合集、短剧、与保留项同目录、共用目录、不在保存根内的条目自动跳过。扫描与清理任务支持暂停 / 继续 / 停止，停止时保留已扫出的部分结果并带提示。

### 缺失文件清理
缺失指数据库有记录、磁盘找不到视频文件。清理只删记录并写抑制，不移动文件；安全阀：无可用保存根直接拒绝，缺失比例超过三成需二次确认。缺失恢复按 `AwemeId` 判重：库中已有同一作品的其他记录时跳过并提示「库中已有该作品的其他记录，无需恢复」；重复清理的恢复属于撤销去重决定，不受此限制。

### 回收站
清单位于 `dy_library_recycle`（原目录、回收目录、完整记录快照）。恢复把目录搬回、按快照补回记录、删除对应抑制并写日志；「一键匹配恢复」遍历未恢复条目自动匹配原目录已重新出现或有回收目录的条目。跨卷移动自动降级为复制后删除。

## 五、视频体检

后台只读报告（`POST /api/library/tasks/health-check`），不改任何文件与记录，检查项：

- 文件完整性：文件缺失、0 字节视频、同目录多条记录、不在已配置保存根内、封面缺失、孤儿目录（磁盘含视频但库中无记录）、纯数字作品目录。
- 命名与作者：作者改名待确认、抖音昵称与库内作者名不一致。
- 重复：同一作品 ID 多条记录、画面相似判定提示。
- 存储与回收站：保存根状态、统一下载根状态、回收站待处理条目。
- 运行环境：残留运行中任务、SQLite `PRAGMA quick_check`、数据库大小与磁盘余量、ffmpeg/ffprobe 可用性。

每项带级别（ok / info / warn / danger）、数量、说明、样例与修复入口（跳到对应页签或系统配置）。

## 六、后台任务与数据库备份

- 后台任务写入 `dy_library_task`：历史迁移、重复扫描、缺失清理、批量删除、视频体检；进度实时更新，最近任务可在「后台任务」页签查看，运行中支持暂停 / 继续 / 停止；超过 12 小时未结束且无控制柄的任务标记失败，避免服务重启后一直转圈。
- 批量整理、清理、改名、批量删除执行前自动备份 SQLite：优先 `VACUUM INTO`，失败时 `wal_checkpoint(FULL)` 后复制，备份文件位于数据库目录 `backup/dy_yyyyMMdd_HHmmss_fff.sqlite`，按文件名保留最近 3 份。
- 视频流播放偏好（自动连播、静音、倍速）存在 `dy_library_setting`，`POST /api/library/playback` 单项保存，不影响存储与命名设置。

## 七、接口与实体

- 主要接口：`GET /api/library/overview`、`GET /api/library/author-renames`、`POST /api/library/author-renames/apply`、`POST /api/library/plan`、`POST /api/library/apply`、`POST /api/library/rollback`、`POST /api/library/duplicates/scan`、`POST /api/library/duplicates/clean`、`GET/POST /api/library/settings`、`POST /api/library/settings/guide-done`、`POST /api/library/playback`、`GET /api/library/missing/scan`、`POST /api/library/videos/query`、`GET /api/library/recycle`、`POST /api/library/recycle/restore`、`POST /api/library/recycle/auto-match`、`GET/POST /api/library/follow-remarks*`、`POST /api/library/tasks/{migrate|scan-duplicates|clean-missing|batch-delete|health-check}`、`GET /api/library/tasks`、`GET /api/library/tasks/{id}`、`POST /api/library/tasks/{id}/pause|resume|stop|ack`、`GET /api/library/tasks/unacked`。
- 新增表：`dy_library_setting`、`dy_library_recycle`、`dy_library_task`、`dy_follow_remark`、`dy_library_hash`、`dy_library_perceptual`、`dy_library_operation`、`dy_library_tombstone`（均在 `BusinessEntityRegistry` 登记，启动时自动建表）。`DouyinFollowed` 新增 `DouyinRemarkName` 列；`LibrarySetting` 新增 `FolderNameTemplate`、`PlaybackAutoNext`、`PlaybackMuted`、`PlaybackSpeed`、`AuthorRenamePolicy`、`GuideVersion`。
