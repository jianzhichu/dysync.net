# dysync.net 后端 API 迁移到 Go —— 可行性 / 复杂度 / Token 消耗评估

> 评估日期：2026-11-22
> 评估对象：`E:\code\dysync` 全量后端（ASP.NET Core 6.0）
> 结论速览：**技术上完全可行，无阻断性依赖；但这是一次「重写」而非「移植」，预计消耗 3.0M–6.5M token（现实值约 4.2M），投入产出比偏低。建议先做 .NET 8/9 升级 + 局部 Go 化验证，而非整体迁移。**

---

## 一、代码规模基线（实测数据）

| 指标 | 数值 |
|---|---|
| 后端生产代码（`.cs`，不含 tests/obj/bin/expand） | **24,838 行 / 973,054 字符 / 114 个文件** |
| 有效代码行（去空行、去注释） | **14,301 行** |
| HTTP 端点（`[HttpGet/Post/...]`） | **66 个**，分布在 6 个 Controller |
| 前端实际调用的 API 路径 | **47 个不同路径** |
| 方法总数（约） | **671 个**，其中 `async Task` **290 个** |
| Model 属性总数 | **1,792 个**，含 **839 个 `[JsonProperty]`** |
| 测试代码 | 1,352 行 / 20 文件（xUnit） |
| 仓库活跃度 | 390 次提交，**近 90 天 98 次** |

### 模块体量分布

| 目录 | 文件数 | 行数 | 迁移难度 |
|---|---|---|---|
| `model/` (dto/entity/response) | 44 | 7,749 | 低（机械量大） |
| `service/` | 18 | 5,450 | **高** |
| `utils/` | 13 | 3,930 | **高** |
| `job/` | 9 | 2,935 | **极高** |
| `Controllers/` | 6 | 1,809 | 中 |
| `repository/` | 6 | 1,567 | **高** |
| `extension/` | 4 | ~900 | 中 |
| 根目录 (`Program.cs` / `Appsettings.cs`) | 2 | 381 | 中 |

### 单体大文件（复杂度热点）

| 文件 | 行数 | 说明 |
|---|---|---|
| `job/DouyinBasicSyncJob.cs` | **2,121** | 同步引擎核心，行为漂移风险最高 |
| `model/response/DouyinFollowInfoResponse.cs` | 1,798 | 抖音响应契约 |
| `model/response/DouyinVideoInfoResponse.cs` | 1,295 | 抖音响应契约 |
| `model/response/DouyinSeriesListResponse.cs` | 1,126 | 抖音响应契约 |
| `utils/FFmpegHelper.cs` | **1,032** | FFmpeg 进程编排 + 硬件加速探测 |
| `extension/ServiceExtension.cs` | 873 | DI / JWT / SqlSugar / Quartz / Serilog 装配 |
| `service/DouyinVideoService.cs` | 844 | |
| `utils/DouyinQrLoginSession.cs` | **822** | CDP 扫码登录会话状态机 |
| `service/DouyinHttpClientService.cs` | 806 | |
| `Controllers/VideoController.cs` | 705 | |
| `Controllers/ConfigController.cs` | 681 | |

---

## 二、关键前置发现（决定可行性的三件事）

### ✅ 发现 1：不需要重写抖音签名算法 —— 最大风险项不存在

`utils/DouyinRequestParamManager.cs` 中，所有风控签名字段**全部置为空字符串**：

```csharp
parameters.Add("msToken", "");
parameters.Add("a_bogus", "");        // ← 空
parameters.Add("verifyFp", "");
parameters.Add("fp", "");
parameters.Add("x-secsdk-web-signature", "");
parameters.Add("x-secsdk-web-expire", "");
```

全仓库搜索 `a_bogus / X-Bogus / webmssdk / _signature` 未发现任何签名算法实现（仅测试用例中出现 URL 字面量）。

**意义**：抖音类项目迁移最大的拦路虎通常是 `a_bogus`/`X-Bogus` 这类 JS 混淆签名算法的逆向与重实现——本项目**完全不依赖**，靠真实 Cookie 直连接口。这一项直接消除了约 40% 的迁移风险。

### ⚠️ 发现 2：存在 1 处闭源二进制依赖（范围极小，可解）

`lib/jzc.http.lib.dll`（7 KB，仓库内无源码）实际有 **1 个调用点**：

```csharp
// Controllers/ConfigController.cs:602
var data = await JianZhiChuHttpHelper.GetTenImage(Appsettings.Get("tagName"));
```

- DLL 仅导出 2 个方法：`JianZhiChuHttpHelper.GetTenImage`、`CheckAppVersion`（后者全仓库未使用）
- 用途：`GetDockerTagVersions()` —— 拉取 Docker 镜像 tag 版本列表，供配置页「检查更新」使用
- 返回体反序列化为 `DouyinApiResponse<List<string>>`
- **Go 侧处理方式**：抓包确认目标 URL 后用 `net/http` 重写（约 30 行），或直接砍掉该功能
- 附带发现：`model/dto/TenImageApiResponse.cs` 这套 DTO 似乎是死代码（该调用点未使用），且是全仓库**唯一**非 UTF-8（GBK）编码的源文件

**风险等级：低。** 不是阻断项，但必须提前决策。

### ⚠️ 发现 3：.NET 6 已于 2024-11-12 EOL

`dy.net.csproj` 中 `<TargetFramework>net6.0</TargetFramework>`。.NET 6 已停止安全支持超过一年。

这与「是否迁移 Go」是**独立且更紧迫**的问题——升级到 net8.0/net9.0 的成本远低于迁移 Go，且能立即拿到性能与安全修复。**无论是否迁 Go，这一项都建议先做。**

### ✅ 发现 4：其他有利条件

- **反射使用极少**（全后端仅 1 处命中），无动态类型加载需要移植
- **`expand/` 目录（740 行）已被 csproj 排除编译**，属死代码，可整体跳过
- **无 Swagger 依赖**（已注释掉），少一个需要重建的子系统
- **前后端已通过 HTTP 完全解耦**（Vue 3 + Vite，98 个前端源文件），Go 只需保持 JSON 契约一致
- **无 SignalR / WebSocket 对外接口**（WebSocket 仅内部用于 CDP），不需要处理实时推送协议兼容

---

## 三、技术栈映射与逐项复杂度

| .NET 组件 | 用途 | Go 对应方案 | 复杂度 | 备注 |
|---|---|---|---|---|
| ASP.NET Core MVC 6.0 | Web API + 模型绑定 | Gin / Echo / chi | 🟢 低 | 66 端点，直接映射 |
| **SqlSugarCore 5.1.4** | **ORM，多数据库** | **GORM + 三方言驱动** | 🔴 **高** | 见下方专项分析 |
| Quartz.NET 3.15 | Cron 定时任务 | robfig/cron v3 / gocron v2 | 🟡 中 | 实测 API 面：`JobKey`×9、`TriggerKey`×5、`TriggerBuilder`×4、`JobBuilder`×2、`IScheduler`×2，含 `IJob`/`IDisposable` 作业基类与运行时动态增删/重启 |
| Serilog (+File/Console/Seq/Async) | 结构化日志 | zap / zerolog + lumberjack | 🟡 中 | 日志文件切割、`DebugLogEnabled` 动态开关、日志查询 API 都要对齐 |
| JwtBearer 6.0 + System.IdentityModel.Tokens.Jwt | 认证 | golang-jwt/jwt v5 | 🟢 低 | 含 `db/jwt.key` 自动生成持久化逻辑 |
| ClockSnowFlake 1.1 | 雪花 ID | bwmarrin/snowflake | 🟢 低 | 注意 WorkId 随机化行为对齐 |
| **Newtonsoft.Json（主导）** | JSON 序列化 | encoding/json + struct tag | 🟡 中 | **839 个 `[JsonProperty]`**，命名策略/空值语义必须逐一对齐 |
| IHttpClientFactory | HTTP 客户端池化 | net/http + resty | 🟢 低 | |
| **ClientWebSocket (CDP)** | Chrome DevTools Protocol | gorilla/websocket 或 chromedp | 🟡 中 | 见下方专项分析 |
| Process（FFmpeg） | 视频合并/转码 | os/exec | 🟡 中 | 见下方专项分析 |
| BackgroundService + Channel | DB 迁移后台 worker | goroutine + channel | 🟢 低 | 语义天然对应 |
| SpaServices / UseStaticFiles | 托管 Vue dist | embed.FS + http.FileServer | 🟢 低 | Go 侧反而更简洁 |
| ResponseCompression | gzip/br | 中间件 | 🟢 低 | |
| CodePagesEncodingProvider | GBK 等编码 | golang.org/x/text/encoding | 🟢 低 | 实际几乎未用到 |
| GlobalExceptionFilter | 统一异常 → `ApiResult` | 中间件 + recover | 🟢 低 | |

### ✅ 专项 A0：同步引擎是规整的模板方法模式 —— 最大文件反而是好消息

`job/DouyinBasicSyncJob.cs`（2,121 行，占全后端 8.5%）经核实是**标准 Template Method 模式**，不是纠缠的巨型过程代码：

```
public abstract class DouyinBasicSyncJob : IJob, IDisposable
  ├─ 抽象/虚扩展点（7 个，边界清晰）：
  │    83:   protected abstract VideoTypeEnum VideoType { get; }
  │    168:  protected virtual  Task BeforeProcessCookies()
  │    175:  protected virtual  Task<List<DouyinCookie>> GetSyncCookies()
  │    189:  protected abstract Task<DouyinVideoInfoResponse> FetchVideoData(cookie, cursor, followed, cate)
  │    212:  protected virtual  string CreateSaveFolder(cookie, item, config, followed, cate)
  │    399:  protected virtual  string GetVideoFileName(cookie, item, config, followed, cate)
  │    479:  protected abstract string GetAuthorAvatarBasePath(cookie)
  └─ 依赖注入：构造函数注入 7 个 Service，经 base(...) 向上传递

6 个薄子类（各 60–200 行，仅覆写上述扩展点）：
  DouYinCollectSyncJob / DouYinFavoritSyncJob / DouyinCollectCustomSyncJob
  DouyinFollowedSyncJob / DouyinMixSyncJob / DouyinSeriesSyncJob
1 个独立 Job（不继承基类）：
  DouyinFollowsAndCollnectsSyncJob : IJob
```

**Go 侧对应方案非常自然**：`type SyncJob interface { ... }` 定义 7 个扩展点 + `type baseSyncJob struct { ... }` 承载公共逻辑 + 子类 struct 内嵌 `baseSyncJob` 并覆写方法。Go 的 struct embedding 恰好就是为这种模式设计的。

**意义**：阶段 5（预估 770K token，占总量最大）的风险低于体量给人的直觉——2,121 行里有清晰的内部边界，可以按扩展点分块移植并逐块验证，而不需要一次性理解整体。**但仍需注意 `IDisposable` 语义**（Go 无对应物，需改为显式 `Close()` 或 `defer`），以及 `_random` 随机延迟模拟人类行为这类反风控细节必须逐处对齐。

### 🔴 专项 A：SqlSugar → GORM（最大工作量来源）

实测 SqlSugar API 使用频次：

```
108× .Where()      81× .Any()       66× .ToList()     64× .Queryable<T>()
 59× .Select()     37× .ToListAsync()  25× .WhereIF()  18× .Insertable()
 18× .ExecuteCommand()  17× .OrderBy() 16× .Updateable<T>()  16× .GroupBy()
 15× .CountAsync()  12× .Deleteable<T>() 11× .Count()   8× .Sum()
  8× .First()       7× .FirstAsync()  4× .AnyAsync()   1× .LeftJoin<T>()
  1× .BeginTran()   1× .CommitTran()  1× .SqlQuery<T>()
```

难点不在 CRUD 语法（可机械转换），而在：

1. **三方言统一**：项目同时支持 **SQLite / MySQL / PostgreSQL**（`DB_TYPE` 环境变量切换）。SqlSugar 用一套 API 屏蔽方言差异；GORM 需要你自己处理方言分支。18 处 `ExecuteCommand()` 裸 SQL 必须逐条审查方言兼容性。
2. **CodeFirst 建表**：`InitializeDatabaseAsync()` 启动时自动建库建表 + `DatabaseIndexHelper` 建索引。GORM `AutoMigrate` 能力弱于 SqlSugar CodeFirst（尤其索引、字段类型映射、SQLite 与 MySQL 的类型差异）。
3. **`WhereIF` 条件拼接**（25 处）：动态查询构造，Go 侧需要手写条件累加，容易漏边界。
4. **`BaseRepository.cs`（432 行）**：泛型基类 + 表达式树。实测全后端有 **25 处表达式树用法**（`Expression<Func<T,bool>>` ×16、`Expression<Func<DouyinCookie,bool>>` ×3、`Expression<Func<T,T>>` ×2、`Expression<Func<T,object>>` ×1，另 3 处 `System.Linq.Expressions` 引用）。Go 1.18+ 泛型可对应泛型基类部分，但**表达式树无对应物**，这 25 处必须全部改写为链式调用、函数字面量或 SQL 字符串——尤其 `GetOpendCookiesAsync(x => !string.IsNullOrWhiteSpace(x.FavSavePath) && ...)` 这类「把 lambda 当查询条件跨层传递」的写法，Go 侧需要改为传 `func(*gorm.DB) *gorm.DB` scope 函数，属于**接口签名层面的改动，会波及调用方**。
5. **租户/连接切换**：`AsTenant` / `CopyNew` 模式，Go 侧需用多 `*gorm.DB` 实例模拟。

### 🟡 专项 B：CDP 扫码登录（~1,450 行状态机）

涉及文件：`utils/DouyinQrLoginSession.cs`(822) + `utils/CdpClient.cs`(250) + `utils/QrBrowserProvider.cs`(374) + `service/DouyinQrLoginService.cs`

实现的是**裸 CDP 协议**（不是高层封装库），包含：

- WebSocket 长连接 + 消息 ID 关联 + 并发收发循环
- `Page.navigate` / `Page.captureScreenshot`（截图转 `data:image/jpeg;base64` 推给前端做「浏览器画面」实时预览）
- `Input.dispatchMouseEvent`（mouseMoved / mousePressed / mouseReleased / mouseWheel）+ `Input.dispatchKeyEvent` —— 让用户**远程操作服务器上的浏览器**过验证码
- `Network.getCookies` 提取 `ttwid` / `sessionid_ss`，判断登录态
- `Runtime.evaluate` 执行 JS 抓二维码（含 base64 与 URL 两种形态回退）
- 浏览器来源三态：本机 Chrome / 本机 Edge（`QrBrowserPath`）/ 远程 `QrBrowserUrl`（Docker 场景，`chromedp/headless-shell` 共享网络命名空间）
- 会话为**单例内存态**（`services.AddSingleton<DouyinQrLoginService>()`），带超时与取消

Go 侧有 `chromedp`，但它是高层封装，**与本项目的手写会话模型不匹配**（本项目需要把浏览器画面持续截图回传 + 注入用户输入，chromedp 的 action 模型做这个很别扭）。**建议直接用 `gorilla/websocket` 手写 CDP，逐方法对照移植**，而非引入 chromedp。

这块**无法靠单元测试验证**，必须有真实浏览器 + 真实抖音账号反复联调，是调试 token 消耗的重灾区。

### 🟡 专项 C：FFmpeg 硬件加速（1,032 行）

`utils/FFmpegHelper.cs`：9 处 `Process.Start`，涵盖 VAAPI / AMD / NVENC 探测与回退、静音音轨合成（`mp3/silent_10.mp3`）、图文合成视频、原画下载、软硬解切换。

难点：**行为强依赖运行环境**（容器内 `/dev/dri`、驱动版本、ffmpeg 编译选项）。Go 的 `os/exec` 本身简单，但**移植后必须在每一类目标环境（x86 Docker / ARM Docker / 裸机 Windows / NAS）重新验证**，且失败模式是静默的（转码出来但花屏/无声/无硬件加速）。

从 README 更新日志看（`0.3.1：FFmpeg AMD 加速 BUG 修复`），这块历史上就是反复出问题的区域。

### 🔴 专项 D：运行时数据库迁移子系统（~1,000 行）—— 建议重设计而非移植

涉及：`service/DatabaseMigrationJobService.cs`(500) + `service/DatabaseMigrationService.cs`(~330) + `service/DatabaseConfigurationService.cs`(355) + `service/QuartzSchemaInitializer.cs`(~290)

功能：用户在 Web 界面点一下，把数据库从 SQLite ⇄ MySQL ⇄ PostgreSQL 在线互迁，带：

- 后台 `BackgroundService` + `Channel` 队列，独立于 HTTP 请求
- 状态持久化到磁盘（**因为迁移完必须重启应用**，状态要跨重启存活）
- 迁移前等待正在运行的 Quartz Job 结束（`WaitForRunningJobsAsync`）
- 失败后恢复调度器（`ResumeSchedulerAfterFailureAsync`）
- 迁移历史记录
- `ApplicationRestartService` 触发进程自重启
- 客户端轮询限流（`TryGetStatus` + `retryAfterSeconds`）

这是**整个项目里最难移植的子系统**，因为它的价值 100% 依赖 SqlSugar 的 CodeFirst + 跨方言能力。在 Go/GORM 下重写等价功能，工作量约等于重新设计一遍。

**建议**：迁移到 Go 时**降级该功能**——改为「导出 SQL dump / 提供迁移脚本」，而不是在线一键互迁。这能省下约 250K–400K token 和大量联调时间，但属于**功能缩水，需要你确认是否可接受**。

---

## 四、可行性结论

### 判定：**可行，无技术阻断项**

| 维度 | 评分 | 说明 |
|---|---|---|
| 依赖可得性 | 🟢 9/10 | 所有 NuGet 包都有成熟 Go 对应物；唯一闭源 DLL 只 1 处调用，可重写或砍掉 |
| 算法可移植性 | 🟢 9/10 | **无签名算法**、无反射、无表达式树之外的 .NET 独有魔法 |
| 契约稳定性 | 🟡 7/10 | 47 个 API 路径 + 839 个 JsonProperty 需逐一对齐；前端不改是硬约束 |
| 数据层可移植性 | 🔴 5/10 | SqlSugar 三方言 + CodeFirst + 在线迁移是主要痛点 |
| 外部交互可验证性 | 🔴 4/10 | 抖音接口、CDP 浏览器、FFmpeg 硬件加速三者都**必须真机联调**，无法离线验证 |
| 团队/维护连续性 | 🔴 4/10 | 近 90 天 98 次提交，**迁移期间主线仍在快速演进**，双轨维护成本高 |

### 最大的非技术风险：**迁移窗口期的代码漂移**

近 90 天 98 次提交意味着主线极其活跃。一次整体迁移预计需要 3–6 周，期间 .NET 侧的每个 bugfix / 新功能都要**手工同步到 Go 侧**，否则迁移完成即落后。这是比 token 成本更容易让项目失败的因素。

### 无法「渐进式」迁移吗？——可以，但要冻结 schema

好消息是前后端已经用 HTTP 解耦，理论上可以用**绞杀者模式（Strangler Fig）**：反向代理后面并行跑 .NET 和 Go 两套，按 Controller 逐个切流量。

但**卡点是两套 ORM 共享同一个数据库**：SqlSugar CodeFirst 拥有 schema 所有权。要让 GORM 和 SqlSugar 同时读写同一库，必须**冻结所有自动建表/改表行为**，schema 变更改为手工 SQL。这是可行的，但需要纪律。

**推荐的渐进式切入顺序**（按「价值/风险比」排序）：

1. **FFmpeg 媒体管线 → Go sidecar**：完全自包含、基于进程调用、不碰数据库。最适合做 PoC，验证工具链与 Docker 多阶段构建。
2. **CDP 扫码登录 → Go sidecar**：自包含（WebSocket + 几个 HTTP 端点），只在最后写一次 Cookie 到 DB。
3. **日志查询端点**（`/api/logs/*`，3 个）：最简单，纯文件读取。
4. 之后再评估是否值得动同步引擎和数据层——**这两块占 60% 工作量，但只贡献 20% 收益**。

---

## 五、Token 消耗预估

### 估算方法（两种独立方法交叉验证）

**方法 A：自底向上按阶段累加**

| 阶段 | 内容 | 读取 | 生成 | 调试迭代 | 小计 |
|---|---|---|---|---|---|
| 0 | 架构勘察 + Go 项目脚手架 + 依赖选型 + 配置体系 | 120K | 25K | 30K | **175K** |
| 1 | Models / DTO / Entity（44 文件 7,749 行，1,792 属性，839 JsonProperty） | 150K | 95K | 60K | **305K** |
| 2 | 数据层（Repository + BaseRepository + 多数据库配置 + 迁移） | 120K | 110K | 150K | **380K** |
| 3 | HTTP 层（6 Controller / 66 端点 + JWT + 异常中间件 + ApiResult） | 90K | 110K | 110K | **310K** |
| 4 | 抖音 HTTP 客户端 + 参数管理 + Cookie/Follow/Common Service | 100K | 90K | 180K | **370K** |
| 5 | **同步引擎 + 定时任务**（BasicSyncJob 2,121 行 + 8 个 Job + Quartz 服务 + Video/Statistics/Merge Service） | 220K | 200K | 350K | **770K** |
| 6 | FFmpeg + 文件工具（FFmpegHelper 1,032 + FileUtils + NfoGenerator + TitleGenerator） | 80K | 85K | 200K | **365K** |
| 7 | QR 登录 / CDP（QrLoginSession + CdpClient + QrBrowserProvider） | 70K | 75K | 230K | **375K** |
| 8 | 测试移植 + Dockerfile/compose + 文档 + 切流 | 60K | 180K | 50K | **290K** |
| | **阶段小计** | | | | **3,340K** |
| + | 抖音真实接口回归联调（不可自动化，多轮往返） | | | | +400K–800K |
| + | 跨会话上下文重建 / 重新规划（约 15%） | | | | +500K |
| | **合计** | | | | **≈ 4.2M–4.6M** |

**方法 B：按有效代码行经验系数**

无自动转换工具的跨语言智能体重写，端到端成本经验值约 **150–250 token / 源有效行**（含读取+生成+编译修复+验证）：

```
14,301 有效行 × 150–250 = 2.1M – 3.6M（核心移植）
+ 抖音真机联调          = 300K – 600K
+ 测试移植              = 250K
+ Docker/CI/文档/切流    = 150K
小计                     = 2.8M – 4.6M
+ 上下文与规划开销 15–20% = 3.2M – 5.5M
```

**两种方法收敛于同一区间**，可信度较高。

### 最终预估

| 情形 | Token | 前提假设 |
|---|---|---|
| 🟢 **乐观** | **3.0M – 3.5M** | 迁移期间 .NET 主线冻结；接受数据库在线迁移功能降级；FFmpeg 硬件加速只保证 x86 Docker 一种环境；抖音接口未发生变更 |
| 🟡 **现实（推荐按此规划）** | **4.0M – 5.0M** | 主线小幅演进需同步；三类部署环境都要验证 FFmpeg；CDP 扫码需多轮真机联调 |
| 🔴 **悲观** | **6.5M+** | 迁移期间抖音接口/风控变更；GORM 在 SQLite↔MySQL↔PG 方言上反复踩坑；FFmpeg 硬件加速在 ARM/NAS 上需逐个排查；要求功能 100% 对齐含在线数据库互迁 |

### Token 消耗的结构性特征（值得注意）

- **读取约占 25%，生成约占 22%，调试迭代约占 53%**。这不是「翻译代码」的任务，而是「让一套依赖真实外部系统的代码重新跑通」的任务。
- **阶段 5（同步引擎）+ 阶段 6/7（FFmpeg/CDP）合计约 1.5M token，占总量 36%**，且这三块**几乎无法离线验证**——每一轮修复都要真机跑一次同步、真机扫一次码、真机转一次码。这是成本最容易失控的地方。
- 若采用**渐进式 sidecar 方案**（第四节推荐路径）而非整体迁移，首次投入可压缩到 **约 600K–900K token**（仅 FFmpeg + CDP + 日志端点），风险可控且能立即验证 Go 化收益是否真实存在。

---

## 六、时间与人力换算

| 方式 | 预计周期 |
|---|---|
| 智能体辅助整体迁移（含人工 review） | **3–6 周** |
| 纯人工（1 名熟练 Go 工程师） | **6–10 周** |
| 渐进式 sidecar PoC（FFmpeg + CDP + 日志） | **3–6 天** |

---

## 七、建议

### 不建议现在做整体迁移，理由：

1. **收益不明确**。Go 化的典型收益是内存占用、镜像体积、单文件部署。但本项目**已经在为内存做优化**（`ConcurrentGarbageCollection=false`、`ServerGarbageCollection=false`、`RetainVMGarbageCollection=false`、`ThreadPoolMaxThreads=100`、`COMPlus_GCConserveMemory=1`），也已经出了 ARM 镜像。这些是「.NET 在 NAS 上内存吃紧」的信号——但**没有实测数据证明 Go 能解决到什么程度**。在没有基线对比前，4.2M token 是在赌一个未量化的收益。
2. **核心价值在抖音抓取逻辑，而这部分无论用什么语言都要持续跟抖音对抗**。语言换不掉这个成本。
3. **主线太活跃**（90 天 98 提交），迁移窗口期的双轨维护成本会吞掉大部分收益。
4. **数据层是硬骨头且收益最低**。SqlSugar → GORM 约占 380K token，但用户完全感知不到差异。

### 建议的替代路径（按优先级）

**第 1 步（必做，与 Go 无关）：升级 net6.0 → net8.0 LTS 或 net9.0**
.NET 6 已于 2024-11-12 停止支持。升级成本低（预计 100K–200K token），立即获得安全修复 + 性能提升 + Tiered PGO 改进。**这件事无论如何都该做。**

**第 2 步（低成本验证收益）：先量化 .NET 侧的真实资源占用**
在目标 NAS 上采集当前镜像的 RSS 峰值、镜像体积、冷启动时间。如果内存 < 300MB，Go 化收益基本可以忽略，讨论就此结束。

**第 3 步（若第 2 步显示确实吃紧）：Go sidecar PoC**
把 **FFmpeg 媒体管线**抽成 Go sidecar（约 600K–900K token，3–6 天）。这块自包含、不碰数据库、进程边界清晰，是验证「Go 能否降低本项目资源占用」的最佳试验田。同时能顺带解决 FFmpeg 这块历史 bug 高发区的技术债。

**第 4 步（仅当 PoC 数据支持）：评估是否继续**
拿 PoC 的实测内存/CPU 数据对比，再决定是否投入剩余 3M+ token 迁移同步引擎与数据层。

---

## 八、如果决定整体迁移，必须先确认的 5 个决策点

1. **数据库在线互迁功能是否可以降级**为「导出/导入 SQL」？（影响 ~300K token 与整个数据层设计）
2. **`GetTenImage`（Docker tag 版本列表）功能**是保留（需抓包重写闭源 DLL 行为）还是砍掉？
3. **目标 Go Web 框架**：Gin（生态最大）/ Echo / chi（最贴近 net/http）？
4. **FFmpeg 硬件加速需要覆盖哪些环境**？（x86 Docker / ARM Docker / 裸机 Windows / NAS 直装）——每增加一个环境约 +80K–150K 调试 token
5. **迁移期间 .NET 主线是否冻结**？若不冻结，需要预留额外 20–30% token 做双轨同步。

---

## 附：本次评估的验证方式

| 结论 | 验证手段 |
|---|---|
| 66 个端点 / 47 个前端调用路径 | `grep` 统计 `[Http*]` 特性 + 前端 `app/src` 中 `/api/` 字面量去重 |
| 24,838 行生产代码 | `find ... -name "*.cs" \| xargs wc -l`，排除 obj/bin/tests/expand |
| 无签名算法 | 全仓库 `grep -iE "a_bogus\|x-bogus\|webmssdk\|_signature\|verifyFp\|msToken"`，确认均为空字符串赋值 |
| 闭源 DLL 仅 1 处调用 | `grep -rn "JianZhiChu\|GetTenImage\|CheckAppVersion"` + 提取 DLL 内类型名字符串 |
| SqlSugar API 面 | `grep` 提取所有 `.Method(` 调用并统计频次 |
| 表达式树 25 处 | `grep -oE "Expression<[^>]*>\|System\.Linq\.Expressions"` 分类统计 |
| Quartz API 面 | `grep -oE "\b(IJobDetail\|ITrigger\|IScheduler\|JobBuilder\|TriggerBuilder\|JobKey\|TriggerKey)\b"` 统计频次 |
| 同步引擎模板方法结构 | 读取 `DouyinBasicSyncJob.cs` 类声明与全部 `abstract`/`virtual` 成员行号，并核实 7 个类的继承关系 |
| 编码问题仅 1 个文件 | 对 114 个 .cs 逐个 `iconv -f UTF-8 -t UTF-8` 校验 |
| Token 预估 | 两种独立方法（阶段累加法 / 有效行系数法）交叉验证，结果收敛 |

**未能验证的部分**（需在实施前补充）：
- Go 侧实际内存/镜像体积收益 —— **无实测数据**，本报告第七节的建议正是基于此缺口
- 抖音接口当前是否仍与代码中的响应契约匹配 —— 需真机调用确认
- `jzc.http.lib.dll` 的 `GetTenImage` 目标 URL —— 需抓包或反编译确认
