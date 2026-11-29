<template>
  <a-card :bordered="false" :body-style="{ padding: '10px' }">
    <a-form :model="formState" :label-col="labelCol" :rules="rules" :wrapper-col="wrapperCol" ref="formRef" label-align="right">
      <div class="form-section storage-section">
        <div class="section-heading">
          <div>
            <h3>媒体存储</h3>
            <p>新内容可保存在本机，或通过 OpenList 的服务端复制写入远端。切换模式不会自动移动历史文件。</p>
          </div>
          <a-tag :color="storageForm.storageType === 2 ? 'purple' : 'blue'">
            当前选择：{{ storageForm.storageType === 2 ? 'OpenList' : '本地存储' }}
          </a-tag>
        </div>
        <a-alert
          v-if="storageForm.requiresCutover"
          type="warning"
          show-icon
          class="storage-alert"
          message="检测到历史 WebDAV 配置或记录"
          description="WebDAV 已停止作为新写入目标。下方配置已尽量从旧地址带入；完成 OpenList 全链路测试并启用后，再手动执行存储接管。"
        />
        <div v-if="storageInventory" class="storage-inventory">
          <div><span>全部视频记录</span><strong>{{ storageInventory.totalRecordCount }}</strong></div>
          <div><span>本地记录</span><strong>{{ storageInventory.localRecordCount }}</strong><small>{{ formatBytes(storageInventory.localDeclaredBytes) }}</small></div>
          <div :class="{ danger: storageInventory.webDavRecordCount > 0 }"><span>待接管 WebDAV</span><strong>{{ storageInventory.webDavRecordCount }}</strong><small>{{ formatBytes(storageInventory.webDavDeclaredBytes) }}</small></div>
          <div><span>OpenList 记录</span><strong>{{ storageInventory.openListRecordCount ?? 0 }}</strong><small>{{ formatBytes(storageInventory.openListDeclaredBytes) }}</small></div>
          <div :class="{ danger: storageInventory.otherStorageRecordCount > 0 }">
            <span>不在当前存储</span><strong>{{ storageInventory.otherStorageRecordCount }}</strong>
          </div>
        </div>
        <a-alert v-if="storageInventory?.otherStorageRecordCount > 0" type="warning" show-icon class="storage-alert"
          :message="`还有 ${storageInventory.otherStorageRecordCount} 条记录不在当前存储`"
          description="OpenList 迁移会优先直接接管同一实例中的历史 WebDAV 文件；本地记录使用中转目录复制。失败项保留原记录和原文件。" />
        <div class="storage-inventory-actions">
          <a-button size="small" :loading="loadingStorageInventory" @click="loadStorageInventory">刷新记录统计</a-button>
        </div>
        <a-form-item label="存储模式">
          <a-radio-group v-model:value="storageForm.storageType" button-style="solid" class="storage-mode-selector">
            <a-radio-button :value="0">本地存储</a-radio-button>
            <a-radio-button :value="2">OpenList 原生 API</a-radio-button>
          </a-radio-group>
        </a-form-item>
        <template v-if="storageForm.storageType === 2">
          <div class="path-flow" aria-label="OpenList 文件流向">
            <div><strong>1. 本地落盘</strong><span>应用先完整写入本地中转目录</span></div>
            <div><strong>2. 源挂载可见</strong><span>OpenList 在源挂载目录看到同一文件</span></div>
            <div><strong>3. 服务端复制</strong><span>OpenList 将文件原子提升到目标基础目录</span></div>
          </div>
          <a-form-item label="OpenList 地址" required>
            <a-input v-model:value="storageForm.endpoint" placeholder="例如 http://192.168.1.2:5244（不要填写 /dav）" />
          </a-form-item>
          <a-form-item label="用户名" required>
            <a-input v-model:value="storageForm.userName" autocomplete="username" maxlength="500" />
          </a-form-item>
          <a-form-item label="密码" required>
            <a-input-password v-model:value="storageForm.password" autocomplete="new-password" :placeholder="storageForm.hasPassword ? '留空表示继续使用已保存密码' : '请输入 OpenList 密码'" />
          </a-form-item>
          <a-form-item label="本地中转目录" required>
            <a-input v-model:value="storageForm.localStagingPath" placeholder="fnOS 数据目录中的绝对路径，例如 /vol1/.../openlist-staging" />
            <div class="field-help">必须是应用可写的本地绝对路径，不是 OpenList 路径。</div>
          </a-form-item>
          <a-form-item label="源挂载目录" required>
            <div class="path-input-row">
              <a-input v-model:value="storageForm.sourcePath" placeholder="例如 /dysync-staging" />
              <a-button :disabled="!canBrowseOpenList" @click="openDirectoryBrowser('sourcePath')"><FolderOpenOutlined />浏览</a-button>
            </div>
            <div class="field-help">该 OpenList 目录必须映射到上面的本地中转目录；两边任务子目录与文件名保持一致。</div>
          </a-form-item>
          <a-form-item label="目标基础目录" required>
            <div class="path-input-row">
              <a-input v-model:value="storageForm.basePath" placeholder="例如 /yidongpan/视频平台同步" />
              <a-button :disabled="!canBrowseOpenList" @click="openDirectoryBrowser('basePath')"><FolderOpenOutlined />浏览</a-button>
            </div>
            <div class="field-help">账号中的收藏、喜欢、关注等相对路径都会追加在这里；不会追加到抖音授权路径之前。</div>
          </a-form-item>
          <a-form-item label="连接状态">
            <div class="connection-state" :class="{ ok: storageTestOk }" aria-live="polite">
              <a-tag :color="storageTestOk ? 'success' : 'default'">{{ storageTestOk ? '完整链路通过' : '需要测试' }}</a-tag>
              <span>{{ storageForm.lastTestMessage || '将验证登录、源挂载可见、服务端复制、Range 读取和删除。' }}</span>
            </div>
          </a-form-item>
        </template>
        <a-form-item class="storage-actions">
          <a-space wrap>
            <a-button v-if="storageForm.storageType === 2" :loading="testingStorage" :disabled="savingStorage" @click="testStorage">测试完整复制链路</a-button>
            <a-button type="primary" :loading="savingStorage" :disabled="testingStorage" @click="saveStorage">
              {{ storageForm.storageType === 2 ? '测试并启用 OpenList' : '启用本地存储' }}
            </a-button>
          </a-space>
        </a-form-item>
      </div>
      <div class="form-section email-section">
        <h3 class="section-title">邮箱通知</h3>
        <a-alert
          type="info"
          show-icon
          class="storage-alert"
          message="用于关注博主开播通知。只有博主卡片同时开启“直播监测”和“开播邮件”时才会发送；同一场直播只发送一次。"
        />
        <a-form-item label="启用邮件通知">
          <a-switch v-model:checked="emailForm.enabled" />
        </a-form-item>
        <a-form-item label="SMTP 服务器" required>
          <div class="email-server-row">
            <a-input v-model:value="emailForm.host" placeholder="例如 smtp.qq.com" />
            <a-input-number v-model:value="emailForm.port" :min="1" :max="65535" placeholder="端口" />
            <a-select v-model:value="emailForm.securityMode" :options="emailSecurityOptions" />
          </div>
        </a-form-item>
        <a-form-item label="SMTP 用户名">
          <a-input v-model:value="emailForm.userName" autocomplete="username" placeholder="通常为完整邮箱地址" />
        </a-form-item>
        <a-form-item label="密码/授权码">
          <a-input-password
            v-model:value="emailForm.password"
            autocomplete="new-password"
            :placeholder="emailForm.hasPassword ? '留空表示继续使用已保存密码' : '请输入邮箱授权码'"
          />
        </a-form-item>
        <a-form-item label="发件邮箱" required>
          <a-input v-model:value="emailForm.fromAddress" placeholder="例如 name@example.com" />
        </a-form-item>
        <a-form-item label="发件人名称">
          <a-input v-model:value="emailForm.fromName" placeholder="dysync.net" maxlength="200" />
        </a-form-item>
        <a-form-item label="收件邮箱" required>
          <a-textarea v-model:value="emailForm.recipients" :rows="3" placeholder="多个邮箱用逗号、分号或换行分隔，最多 20 个" />
        </a-form-item>
        <a-form-item label="测试状态">
          <a-tag :color="emailForm.lastTestedAt ? 'success' : 'default'">{{ emailForm.lastTestMessage || '尚未测试' }}</a-tag>
        </a-form-item>
        <a-form-item class="storage-actions">
          <a-space wrap>
            <a-button :loading="testingEmail" @click="testEmail">发送测试邮件</a-button>
            <a-button type="primary" :loading="savingEmail" @click="saveEmail">保存邮箱设置</a-button>
          </a-space>
        </a-form-item>
      </div>
      <div class="form-section migration-section">
        <h3 class="section-title">存储迁移</h3>
        <a-alert type="warning" show-icon class="storage-alert"
          message="迁移始终由你手动启动"
          description="先测试并启用 OpenList，再预检和创建任务。升级、保存配置、启用 OpenList 都不会自动迁移或删除旧文件。历史 WebDAV 文件若在同一 OpenList 中可见，会校验后直接接管。" />
        <div class="migration-toolbar">
          <div class="migration-toolbar__primary">
            <a-button :disabled="storageForm.storageType !== 2" :loading="preflighting" @click="runMigrationPreflight">迁移预检</a-button>
            <label class="concurrency-control"><span>并发数</span><a-select v-model:value="migrationConcurrency" :options="concurrencyOptions" /></label>
            <a-button type="primary" :disabled="!migrationPreflight?.canStart" :loading="creatingMigration" @click="confirmCreateMigration">创建任务</a-button>
          </div>
          <div class="migration-toolbar__secondary">
            <router-link to="/tasks"><a-button>前往任务中心</a-button></router-link>
            <a-button danger @click="failedRemovalModal?.open()">删除全部迁移失败记录</a-button>
            <a-button :loading="archivingMigrationHistory" @click="confirmArchiveMigrationHistory">隐藏已结束历史</a-button>
          </div>
        </div>
        <a-descriptions v-if="migrationPreflight" size="small" bordered class="migration-summary" :column="{ xs: 1, sm: 2, md: 4 }">
          <a-descriptions-item label="待接管记录">{{ migrationPreflight.recordCount }}</a-descriptions-item>
          <a-descriptions-item label="本地记录">{{ migrationPreflight.localRecordCount }}</a-descriptions-item>
          <a-descriptions-item label="历史 WebDAV">{{ migrationPreflight.legacyWebDavRecordCount }}</a-descriptions-item>
          <a-descriptions-item label="可直接接管">{{ migrationPreflight.adoptableCount }}</a-descriptions-item>
          <a-descriptions-item label="需复制/回源">{{ migrationPreflight.transferRequiredCount }}</a-descriptions-item>
          <a-descriptions-item label="本地可读">{{ migrationPreflight.readableFileCount }}</a-descriptions-item>
          <a-descriptions-item label="缺失">{{ migrationPreflight.missingFileCount }}</a-descriptions-item>
          <a-descriptions-item label="总大小">{{ formatBytes(migrationPreflight.totalBytes) }}</a-descriptions-item>
          <a-descriptions-item label="无效 Cookie">{{ migrationPreflight.invalidCookieCount }}</a-descriptions-item>
          <a-descriptions-item label="未配置路径">{{ migrationPreflight.missingTargetPathCount }}</a-descriptions-item>
          <a-descriptions-item label="路径冲突">{{ migrationPreflight.conflictCount }}</a-descriptions-item>
          <a-descriptions-item label="目标容量">未知</a-descriptions-item>
        </a-descriptions>
        <a-alert v-for="error in migrationPreflight?.errors || []" :key="error" type="error" show-icon class="migration-message" :message="error" />
        <a-alert v-for="warning in migrationPreflight?.warnings || []" :key="warning" type="warning" show-icon class="migration-message" :message="warning" />

        <div v-if="migrationDetail?.task" class="migration-task">
          <div class="migration-task-head">
            <div>
              <a-tag :color="migrationStatusColor">{{ migrationDetail.statusText }}</a-tag>
              <span class="migration-task-id">任务 {{ migrationDetail.task.id }}</span>
            </div>
            <span>{{ migrationDetail.task.successCount + migrationDetail.task.failedCount + (migrationDetail.task.removedCount || 0) }}/{{ migrationDetail.task.totalCount }}</span>
          </div>
          <div class="migration-counts">
            <span>成功 {{ migrationDetail.task.successCount }}</span>
            <span>警告 {{ migrationDetail.task.warningCount }}</span>
            <span>失败 {{ migrationDetail.task.failedCount }}</span>
            <span>等待 {{ migrationDetail.task.pendingCount }}</span>
            <span v-if="migrationDetail.task.removedCount">已删记录 {{ migrationDetail.task.removedCount }}</span>
          </div>
          <div v-if="migrationDetail.currentFile" class="migration-current" :title="migrationDetail.currentFile">当前：{{ migrationDetail.currentFile }}</div>
          <a-alert v-if="migrationDetail.task.errorMessage" type="warning" show-icon class="migration-message" :message="migrationDetail.task.errorMessage" />
          <a-space wrap class="migration-actions">
            <a-button v-if="migrationDetail.canPause" @click="migrationAction('pause')">暂停</a-button>
            <a-button v-if="migrationDetail.canResume" type="primary" @click="migrationAction('resume')">恢复</a-button>
            <a-button v-if="migrationDetail.canCancel" danger @click="confirmMigrationAction('cancel', '确认取消该迁移任务？已成功项不会自动回滚。')">取消</a-button>
            <a-button v-if="migrationDetail.canRetryFailed" @click="migrationAction('retry-failed')">重试失败项</a-button>
            <a-button v-if="migrationDetail.canRollback" @click="confirmMigrationAction('rollback', '确认整批回滚？本地来源会验证旧主媒体，WebDAV 来源会验证原远端文件，然后恢复原记录。')">整批回滚</a-button>
            <a-button v-if="migrationDetail.canCleanup" danger @click="confirmMigrationAction('cleanup', '确认清理迁移成功项的旧本地文件？WebDAV 直接接管项不会删除同一远端媒体。清理后不能回滚。')">清理成功项</a-button>
            <a-button v-if="migrationDetail.canArchive" @click="confirmMigrationAction('archive', '确认隐藏该迁移历史？视频记录、文件和失败条目不会被删除。')">隐藏历史</a-button>
          </a-space>

          <div class="migration-list-tools">
            <strong>条目</strong>
            <a-select v-model:value="migrationStageFilter" allow-clear placeholder="全部状态" style="width: 150px" :options="migrationStageOptions" @change="loadMigrationItems(1)" />
          </div>
          <a-list size="small" bordered :data-source="migrationItems" class="migration-list">
            <template #renderItem="{ item }">
              <a-list-item>
                <div class="migration-item">
                  <div class="migration-item-main">
                    <a-tag :color="itemStageColor(item.stage)">{{ itemStageText(item.stage) }}</a-tag>
                    <span class="migration-path" :title="item.oldVideoPath">{{ item.oldVideoPath || item.videoId }}</span>
                  </div>
                  <div v-if="item.errorMessage" class="migration-error">{{ item.errorMessage }}</div>
                  <div v-if="item.warningMessage" class="migration-warning">{{ item.warningMessage }}</div>
                </div>
              </a-list-item>
            </template>
          </a-list>
          <a-pagination v-if="migrationItemTotal > migrationPageSize" size="small" :current="migrationPage" :page-size="migrationPageSize" :total="migrationItemTotal" show-less-items @change="loadMigrationItems" />
        </div>
      </div>
      <!-- 任务调度配置 -->
      <div class="form-section">
        <h3 class="section-title">任务调度</h3>

        <a-form-item has-feedback label="同步周期" name="Cron" :wrapper-col="{ span: 20 }">
          <a-input v-model:value="formState.Cron" inputmode="numeric" placeholder="同步间隔，最小 15 分钟" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>同步任务执行间隔（分钟），最小15分钟，建议使用默认值</span>
          </div>
        </a-form-item>

        <a-form-item has-feedback label="单次最多" name="BatchCount" :wrapper-col="{ span: 20 }">
          <a-input v-model:value="formState.BatchCount" inputmode="numeric" placeholder="每次下载数量上限，10–40" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>每次任务最多下载数量：10-40，拉取视频数据超出该值将会等待下次任务执行。</span>
          </div>
        </a-form-item>

        <a-form-item has-feedback label="仅新视频" name="OnlySyncNew" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.OnlySyncNew" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，仅同步最近的一页数据（仅对默认收藏夹和点赞视频有效），避免突然大量下载，导致风控</span>
          </div>
        </a-form-item>
      </div>

      <div class="form-section">
        <h3 class="section-title">画质与日志</h3>
                <a-form-item label="视频画质" name="VideoQuality">
                  <a-radio-group v-model:value="formState.VideoQuality" button-style="solid" size="small">
                    <a-radio-button :value="0">原画 (302直链/极清)</a-radio-button>
                    <a-radio-button :value="1080">1080P 超清</a-radio-button>
                    <a-radio-button :value="720">720P 高清</a-radio-button>
                  </a-radio-group>
                </a-form-item>
                <a-form-item label="视频编码" name="VideoEncoder">
                  <a-radio-group v-model:value="formState.VideoEncoder" button-style="solid" size="small">
                    <a-radio-button :value="265">H265 (优先)</a-radio-button>
                    <a-radio-button :value="264">H264 (兼容)</a-radio-button>
                  </a-radio-group>
                  <div class="flex items-start mt-1 text-sm text-gray-500">
                    <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
                    <span v-if="formState.VideoEncoder === 265">优先下载 H.265；没有可用 H.265 码流时回退到 H.264。</span><span v-else>优先下载 H.264；没有可用 H.264 码流时回退到 H.265。</span>
                  </div>
                </a-form-item>
        <a-form-item label="Debug 日志" name="DebugLogEnabled"><a-switch v-model:checked="formState.DebugLogEnabled" /></a-form-item>
      </div>

      <!-- 文件保存配置 -->
      <div class="form-section">
        <h3 class="section-title">博主视频</h3>

        <!-- <a-form-item has-feedback label="默认规则" name="UperUseViedoTitle" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.UperUseViedoTitle" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将使用原标题作为文件名，未开启且未设置标题规则模板，则默认用视频id命名</span>
          </div>
        </a-form-item> -->

        <!-- <a-form-item has-feedback label="统一存储" name="UperSaveTogether" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.UperSaveTogether" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，所有博主视频直接都存一个根目录；关闭后，按博主名称创建文件夹单独存储。</span>
          </div>
        </a-form-item> -->

        <!-- 模板相关配置：只有关闭"标题当文件名"时才显示 -->
        <a-form-item has-feedback label="标题模板" name="FollowedTitleTemplate" :wrapper-col="{ span: 12 }" v-if="!formState.UperUseViedoTitle">
          <a-select v-model:value="formState.FollowedTitleTemplate" :options="template_options" mode="multiple" size="middle" placeholder="请选择占位符组合"></a-select>
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <p></p>
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span style="color: red">
              请选择文件名占位符和模板分隔符（文件名命名规则配置仅博主视频有效，不配置默认使用视频id作为文件名）
            </span>
          </div>
        </a-form-item>

        <a-form-item has-feedback label="分隔符" name="FollowedTitleSeparator" :wrapper-col="{ span: 12 }" v-if="!formState.UperUseViedoTitle">
          <a-input v-model:value="formState.FollowedTitleSeparator" placeholder="请输入分隔符（如 - _ 或空）" style="width: 200px" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>
              占位符之间的连接符（如“-”“_”“.”），为空则直接拼接,不要使用无法用来作为文件名得特殊字符
            </span>
          </div>
        </a-form-item>

        <!-- 完整模板预览：只有关闭"标题当文件名"时才显示 -->
        <a-form-item label="标题预览" :wrapper-col="{ span: 12 }" v-if="!formState.UperUseViedoTitle">
          <a-input v-model:value="formState.FullFollowedTitleTemplate" placeholder="自定义标题预览" disabled style="background: #f5f5f5" />
        </a-form-item>
      </div>

      <div class="form-section" v-if="downImgVideo">
        <h3 class="section-title">图文视频</h3>

        <a-form-item has-feedback label="下载图文视频" name="DownImageVideo" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.DownImageVideo" @change="downImageVideoHandler" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将图片文件和音频文件合成为视频文件</span>
          </div>
        </a-form-item>
        <!-- <a-form-item v-if="formState.DownImageVideo" has-feedback label="单独存储" name="ImageViedoSaveAlone" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.ImageViedoSaveAlone" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>
              开启后，图文视频统一存入抖音授权 Cookie 配置的目录，且需提前配置该存储路径。关闭后，则按类型分别存入对应文件夹（如收藏视频存入收藏视频目录）
            </span>
          </div>
        </a-form-item> -->
        <a-form-item has-feedback label="保留音频" name="DownMp3" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.DownMp3" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将保留音频文件</span>
          </div>
        </a-form-item>

        <a-form-item has-feedback label="保留图片" name="DownImage" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.DownImage" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将保留图片文件</span>
          </div>
        </a-form-item>

        <a-form-item has-feedback label="默认音频" name="AudioFile" :wrapper-col="{ span: 20 }">
          <!-- 仅保留检测按钮 -->
          <div class="audio-check-wrapper" style="display: flex; align-items: center; gap: 16px;">
            <a-button type="primary" @click="checkAudioList">
              <play-circle-outlined /> 音频列表
            </a-button>
          </div>

          <!-- 提示文本调整 -->
          <div class="flex items-start mt-1 text-sm text-gray-500" style="color:red">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>当下载图文视频时，音频因版权原因无法下载时，将用该音频文件作为合成视频的音频(仅支持mp3、wav)</span>
          </div>
        </a-form-item>

        <a-modal v-model:visible="audioListModalVisible" title="发现音频" width="666px" destroyOnClose @ok="closeAudioListModal" @cancel="closeAudioListModal">
          <div class="audio-list-container" style="max-height: 500px; overflow-y: auto; padding: 10px 0;">
            <!-- 空列表提示 -->
            <div v-if="audioList.length === 0" style="text-align: center; padding: 40px; color: #999;">
              暂无可用音频文件
            </div>

            <!-- 音频列表（嵌入原生audio播放器） -->
            <a-list v-else bordered :data-source="audioList" item-layout="horizontal">
              <template #renderItem="{item}">
                <a-list-item>
                  <a-list-item-meta :title="item.filename " />
                  <template #actions>
                    <!-- 替换原播放按钮，嵌入原生HTML音频播放器 -->
                    <audio class="native-audio-player" controls :src="'/api/config/getmp3?name='+item.filename" preload="none" @play="handleAudioPlay($event.target)">
                      您的浏览器不支持HTML5音频播放器，请升级浏览器后重试。
                    </audio>
                  </template>
                </a-list-item>
              </template>
            </a-list>
          </div>
        </a-modal>
      </div>

      <div class="form-section">
        <h3 class="section-title">动态视频</h3>

        <a-form-item has-feedback label="下载动态视频" name="DownDynamicVideo" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.DownDynamicVideo" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将下载动态视频（多个短的小视频拼接-合成）</span>
          </div>
        </a-form-item>
        <a-form-item v-if="formState.DownDynamicVideo" has-feedback label="保留原视频" name="KeepDynamicVideo" :wrapper-col="{ span: 20 }">
          <a-switch v-model:checked="formState.KeepDynamicVideo" />
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>开启后，将保留合成视频之前的每个短视频（动态视频会有多个独立的短视频文件，可以选择保留-但不建议，否则emby会出现很多没有封面的视频...）</span>
          </div>
        </a-form-item>
      </div>

      <!-- 系统配置 -->
      <div class="form-section">
        <h3 class="section-title">其他配置</h3>

        <a-form-item v-show="formState.AutoDistinct" has-feedback label="去重优先级" name="PriorityLevel" :wrapper-col="{ span: 20 }">
          <!-- Tag 拖拽容器 -->
          <div class="tag-drag-container">
            <!-- Tag 拖拽容器（绑定 ref 供 Sortable 初始化） -->
            <div ref="tagContainer" class="tag-list">
              <a-tag v-for="(item, index) in tagData" :key="item.id" class="sortable-tag" color="blue">
                <!-- 用 "≡" 符号替代 a-icon 作为拖拽手柄 -->
                <span class="drag-handle" style="margin-right: 6px; cursor: move;">≡</span>
                {{ item.name }}
              </a-tag>
            </div>
          </div>
          <div class="flex items-start mt-1 text-sm text-gray-500">
            <InfoCircleOutlined class="text-blue-400 mr-1 mt-0.5" />
            <span>同一个视频同时存在在多个类型的视频分类时，按照优先级保优先级最高的一个。
              鼠标放到≡，点击鼠标左键即可拖拽调整优先级，</span>
          </div>
        </a-form-item>
        <a-form-item label="视频编码" name="VideoEncoder">
          <a-radio-group v-model:value="formState.VideoEncoder" button-style="solid">
            <a-radio-button :value="264">H264</a-radio-button>
            <a-radio-button :value="265">H265</a-radio-button>
          </a-radio-group>
        </a-form-item>
        <a-form-item label="关闭刮削" name="CloseNfo">
              <a-switch v-model:checked="formState.CloseNfo" />

        </a-form-item>
      </div>

      <!-- 操作按钮 -->
      <a-form-item :wrapper-col="{ span: 12, offset: 5 }" class="form-actions">
        <a-space size="middle">
          <a-button type="primary" @click="onUpdate" v-if="componentDisabled">
            <SaveOutlined />修改配置
          </a-button>
          <a-button type="primary" danger @click="onSubmit" v-if="!componentDisabled">
            <CheckOutlined />确认保存
          </a-button>
          <a-button type="default" @click="onCancel" v-if="!componentDisabled">取消</a-button>
        </a-space>
      </a-form-item>
    </a-form>
  </a-card>

  <div class="config-float-btn-container" :class="{ open: floatMenuVisible }">
    <!-- 主按钮 -->
    <a-tooltip title="配置导出导入" placement="left">
      <a-button class="main-float-btn" type="primary" shape="circle" :aria-expanded="floatMenuVisible" aria-label="导入或导出配置" @click="floatMenuVisible = !floatMenuVisible">
        <shake-outlined />
      </a-button>
    </a-tooltip>

    <!-- 子按钮容器（新增：绝对定位向上展开） -->
    <div class="float-sub-btn-wrapper">
      <!-- 关键修改：添加 Tooltip 组件包裹导出按钮 -->
      <a-tooltip title="导出配置" placement="left">
        <a-button class="sub-float-btn export-btn" type="default" shape="circle" @click="exportConfig">
          <CloudDownloadOutlined />
        </a-button>
      </a-tooltip>
      <!-- 关键修改：添加 Tooltip 组件包裹导入按钮 -->
      <a-tooltip title="导入配置" placement="left">
        <a-button class="sub-float-btn import-btn" type="default" shape="circle" @click="triggerImportFile">
          <CloudUploadOutlined />
        </a-button>
      </a-tooltip>
    </div>

    <input ref="importFileInput" type="file" accept=".json" class="import-file-input" @change="handleImportFile">
  </div>
  <div class="top-right-float-btn-container" v-if="false">
    <a-tooltip title="重置所有刮削" placement="bottom">
      <a-button class="top-right-float-btn" type="primary" shape="circle" @click="renfo">
        <bulb-outlined />
      </a-button>
    </a-tooltip>
  </div>
  <a-modal
    v-model:visible="directoryBrowserVisible"
    :title="directoryBrowserField === 'sourcePath' ? '选择 OpenList 源挂载目录' : '选择 OpenList 目标基础目录'"
    ok-text="选择当前目录"
    cancel-text="取消"
    :confirm-loading="directoryBrowserLoading"
    :ok-button-props="{ disabled: directoryBrowserLoading }"
    @ok="selectCurrentDirectory"
  >
    <div class="directory-browser">
      <div class="directory-browser__path">
        <a-button size="small" :disabled="directoryBrowserPath === '/' || directoryBrowserLoading" @click="browseParentDirectory">
          <ArrowUpOutlined />上一级
        </a-button>
        <code :title="directoryBrowserPath">{{ directoryBrowserPath }}</code>
      </div>
      <a-alert v-if="directoryBrowserError" type="error" show-icon :message="directoryBrowserError" />
      <a-spin :spinning="directoryBrowserLoading">
        <a-empty v-if="!directoryBrowserLoading && directoryEntries.length === 0 && !directoryBrowserError" description="当前目录没有子目录，可直接选择当前目录" />
        <div v-else class="directory-browser__list">
          <button v-for="entry in directoryEntries" :key="entry.path" type="button" @click="browseDirectory(entry.path)">
            <FolderOpenOutlined />
            <span :title="entry.name">{{ entry.name }}</span>
          </button>
        </div>
      </a-spin>
    </div>
  </a-modal>
  <FailedMigrationRecordRemovalModal ref="failedRemovalModal" @completed="onFailedRecordsRemoved" />
</template>

<script lang="ts" setup>
import { reactive, toRaw, ref, watch, onMounted, computed, nextTick } from 'vue';
import type { UnwrapRef } from 'vue';
import { Form, Tooltip } from 'ant-design-vue';
import type { Rule } from 'ant-design-vue/es/form';
import type { FormInstance } from 'ant-design-vue';
import { useApiStore } from '@/store';
import { message, Modal } from 'ant-design-vue';
import type { UploadProps } from 'ant-design-vue/es/upload/interface';
import FailedMigrationRecordRemovalModal from '@/components/FailedMigrationRecordRemovalModal.vue';

import {
  InfoCircleOutlined,
  SaveOutlined,
  CheckOutlined,
  ToolOutlined,
  CloudDownloadOutlined,
  CloudUploadOutlined,
  UploadOutlined,
  FolderOpenOutlined,
  ArrowUpOutlined,
} from '@ant-design/icons-vue';

// 表单引用
const formRef = ref<FormInstance>();

const storageForm = reactive({
  storageType: 0,
  endpoint: '',
  basePath: '/dysync',
  localStagingPath: '',
  sourcePath: '',
  userName: '',
  password: '',
  hasPassword: false,
  allowInvalidCertificate: false,
  lastTestedAt: null as string | null,
  lastTestMessage: '',
  requiresCutover: false,
  suggestedFromLegacy: false,
});
const hydratingStorage = ref(false);
const testingStorage = ref(false);
const savingStorage = ref(false);
const storageTestOk = ref(false);
const storageInventory = ref<any>(null);
const loadingStorageInventory = ref(false);
const directoryBrowserVisible = ref(false);
const directoryBrowserLoading = ref(false);
const directoryBrowserField = ref<'sourcePath' | 'basePath'>('basePath');
const directoryBrowserPath = ref('/');
const directoryBrowserError = ref('');
const directoryEntries = ref<any[]>([]);
const canBrowseOpenList = computed(() => Boolean(
  storageForm.endpoint.trim() && storageForm.userName.trim()
  && (storageForm.password || storageForm.hasPassword)
));
const emailForm = reactive({
  enabled: false,
  host: '',
  port: 465,
  securityMode: 2,
  userName: '',
  password: '',
  hasPassword: false,
  fromAddress: '',
  fromName: 'dysync.net',
  recipients: '',
  lastTestedAt: null as string | null,
  lastTestMessage: '',
});
const emailSecurityOptions = [
  { value: 2, label: 'SSL/TLS（常用 465）' },
  { value: 1, label: 'STARTTLS（常用 587）' },
  { value: 0, label: '不加密' },
];
const testingEmail = ref(false);
const savingEmail = ref(false);
const migrationPreflight = ref<any>(null);
const migrationDetail = ref<any>(null);
const migrationItems = ref<any[]>([]);
const migrationItemTotal = ref(0);
const migrationPage = ref(1);
const migrationPageSize = 10;
const migrationStageFilter = ref<number | undefined>(undefined);
const migrationConcurrency = ref(1);
const preflighting = ref(false);
const creatingMigration = ref(false);
const archivingMigrationHistory = ref(false);
const failedRemovalModal = ref<InstanceType<typeof FailedMigrationRecordRemovalModal> | null>(null);
const concurrencyOptions = [1, 2, 3].map(value => ({ value, label: String(value) }));
const migrationStageOptions = [
  { value: 0, label: '等待' }, { value: 1, label: '上传' }, { value: 2, label: '校验' },
  { value: 3, label: '提交' }, { value: 4, label: '成功' }, { value: 5, label: '附件警告' },
  { value: 6, label: '失败' }, { value: 7, label: '已清理' }, { value: 8, label: '已回滚' },
  { value: 9, label: '记录已删除' },
];

const formatBytes = (value = 0) => {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let size = Number(value || 0), unit = 0;
  while (size >= 1024 && unit < units.length - 1) { size /= 1024; unit++; }
  return `${size.toFixed(unit === 0 ? 0 : 2)} ${units[unit]}`;
};
const itemStageText = (stage: number) => migrationStageOptions.find(x => x.value === stage)?.label || String(stage);
const itemStageColor = (stage: number) => stage === 6 ? 'error' : stage === 5 ? 'warning' : stage === 9 ? 'default' : stage >= 4 ? 'success' : 'processing';
const migrationStatusColor = computed(() => {
  const status = migrationDetail.value?.task?.status;
  return status === 4 ? 'warning' : status === 5 ? 'default' : status === 7 || status === 8 || status === 3 ? 'success' : status === 2 ? 'orange' : 'processing';
});

const runMigrationPreflight = async () => {
  preflighting.value = true;
  try {
    const res = await useApiStore().StorageMigrationPreflight();
    if (res.code !== 0) throw new Error(res.message || '迁移预检失败');
    migrationPreflight.value = res.data;
    if (res.data.canStart) message.success('迁移预检通过，请确认摘要后手动创建任务');
    else message.warning('迁移预检未通过');
  } catch (error: any) { message.error(error?.message || '迁移预检失败'); }
  finally { preflighting.value = false; }
};

const confirmCreateMigration = () => Modal.confirm({
  title: '创建存储迁移任务',
  content: `将按当前快照接管 ${migrationPreflight.value?.recordCount || 0} 条旧存储记录，并发 ${migrationConcurrency.value}。旧文件不会自动删除。`,
  async onOk() {
    creatingMigration.value = true;
    try {
      const res = await useApiStore().CreateStorageMigration({ concurrency: migrationConcurrency.value, configurationFingerprint: migrationPreflight.value.configurationFingerprint });
      if (res.code !== 0) throw new Error(res.message || '创建失败');
      message.success('迁移任务已创建');
      migrationPreflight.value = null;
      await loadLatestMigration();
    } catch (error: any) {
      message.error(error?.message || '创建迁移任务失败');
      throw error;
    } finally { creatingMigration.value = false; }
  },
});

const loadMigrationItems = async (page = migrationPage.value) => {
  const id = migrationDetail.value?.task?.id;
  if (!id) return;
  migrationPage.value = page;
  const res = await useApiStore().StorageMigrationItems(id, page, migrationPageSize, migrationStageFilter.value);
  if (res.code === 0) { migrationItems.value = res.data.items || []; migrationItemTotal.value = res.data.totalCount || 0; }
};

const loadLatestMigration = async () => {
  const res = await useApiStore().LatestStorageMigration();
  if (res.code === 0 && res.data?.task) {
    migrationDetail.value = res.data;
    await loadMigrationItems(migrationPage.value);
  } else if (res.code === 0) {
    migrationDetail.value = null;
    migrationItems.value = [];
    migrationItemTotal.value = 0;
  }
};

const migrationAction = async (action: string) => {
  const id = migrationDetail.value?.task?.id;
  if (!id) return;
  const res = await useApiStore().StorageMigrationAction(id, action);
  if (res.code !== 0) throw new Error(res.message || '操作失败');
  message.success('操作成功');
  await Promise.all([loadLatestMigration(), loadStorageInventory()]);
};

const confirmMigrationAction = (action: string, content: string) => Modal.confirm({ title: '请确认', content, async onOk() { await migrationAction(action); } });

const confirmArchiveMigrationHistory = () => Modal.confirm({
  title: '隐藏已结束的迁移历史？',
  content: 'OpenList 新任务只有在已清理、已回滚或没有成功项时才会隐藏；只读的旧 WebDAV 迁移历史也可直接隐藏。视频记录和文件不会被删除。',
  async onOk() {
    archivingMigrationHistory.value = true;
    try {
      const res = await useApiStore().ArchiveStorageMigrationHistory();
      if (res.code !== 0) throw new Error(res.message || '隐藏迁移历史失败');
      message.success(res.data?.message || '迁移历史已隐藏');
      await loadLatestMigration();
    } finally { archivingMigrationHistory.value = false; }
  },
});

const onFailedRecordsRemoved = async () => {
  await Promise.all([loadLatestMigration(), loadStorageInventory()]);
};

const storagePayload = () => ({
  storageType: storageForm.storageType,
  endpoint: storageForm.endpoint.trim(),
  basePath: storageForm.basePath.trim() || '/dysync',
  localStagingPath: storageForm.localStagingPath.trim(),
  sourcePath: storageForm.sourcePath.trim(),
  userName: storageForm.userName.trim(),
  password: storageForm.password,
  allowInvalidCertificate: storageForm.allowInvalidCertificate,
});

const validateStorageForm = () => {
  if (storageForm.storageType !== 2) return;
  if (!/^https?:\/\//i.test(storageForm.endpoint.trim())) throw new Error('请填写有效的 OpenList HTTP/HTTPS 地址。');
  if (!storageForm.userName.trim()) throw new Error('OpenList 用户名不能为空。');
  if (!storageForm.password && !storageForm.hasPassword) throw new Error('OpenList 密码不能为空。');
  if (!storageForm.localStagingPath.trim().startsWith('/')) throw new Error('本地中转目录必须是绝对路径。');
  if (!storageForm.sourcePath.trim().startsWith('/')) throw new Error('OpenList 源挂载目录必须以 / 开头。');
  if (!storageForm.basePath.trim().startsWith('/')) throw new Error('OpenList 目标基础目录必须以 / 开头。');
};

const browseDirectory = async (path: string) => {
  directoryBrowserLoading.value = true;
  directoryBrowserError.value = '';
  try {
    validateStorageForm();
    const res = await useApiStore().OpenListDirectories({ ...storagePayload(), path });
    if (res.code !== 0) throw new Error(res.message || '读取 OpenList 目录失败');
    directoryBrowserPath.value = res.data?.path || path || '/';
    directoryEntries.value = res.data?.directories || [];
  } catch (error: any) {
    directoryEntries.value = [];
    directoryBrowserError.value = error?.message || '读取 OpenList 目录失败';
  } finally {
    directoryBrowserLoading.value = false;
  }
};

const openDirectoryBrowser = async (field: 'sourcePath' | 'basePath') => {
  directoryBrowserField.value = field;
  directoryBrowserVisible.value = true;
  await browseDirectory(storageForm[field].trim() || '/');
};

const browseParentDirectory = async () => {
  const segments = directoryBrowserPath.value.split('/').filter(Boolean);
  segments.pop();
  await browseDirectory(segments.length ? `/${segments.join('/')}` : '/');
};

const selectCurrentDirectory = () => {
  storageForm[directoryBrowserField.value] = directoryBrowserPath.value;
  directoryBrowserVisible.value = false;
};

watch(
  () => [storageForm.storageType, storageForm.endpoint, storageForm.basePath, storageForm.localStagingPath,
    storageForm.sourcePath, storageForm.userName, storageForm.password],
  () => {
    if (hydratingStorage.value) return;
    storageTestOk.value = false;
    migrationPreflight.value = null;
  },
);

const getStorageConfig = async () => {
  try {
    const res = await useApiStore().StorageConfig();
    if (res.code === 0) {
      hydratingStorage.value = true;
      Object.assign(storageForm, res.data, {
        storageType: res.data.storageType === 1 ? 2 : res.data.storageType,
        localStagingPath: res.data.localStagingPath || '',
        password: '',
      });
      storageTestOk.value = Boolean(res.data.lastTestedAt);
      await nextTick();
      hydratingStorage.value = false;
    }
  } catch (error) {
    hydratingStorage.value = false;
    console.error('获取存储配置失败:', error);
    message.error('获取存储配置失败，请刷新页面重试');
  }
};

const loadStorageInventory = async () => {
  loadingStorageInventory.value = true;
  try {
    const res = await useApiStore().StorageInventory();
    if (res.code !== 0) throw new Error(res.message || '获取存储记录统计失败');
    storageInventory.value = res.data;
  } catch (error: any) {
    message.error(error?.message || '获取存储记录统计失败');
  } finally {
    loadingStorageInventory.value = false;
  }
};

const testStorage = async () => {
  testingStorage.value = true;
  try {
    validateStorageForm();
    const res = await useApiStore().TestStorage(storagePayload());
    if (res.code !== 0) throw new Error(res.message || '连接测试失败');
    storageTestOk.value = true;
    storageForm.lastTestMessage = res.data?.message || '连接测试成功';
    message.success(storageForm.lastTestMessage);
  } catch (error: any) {
    storageTestOk.value = false;
    storageForm.lastTestMessage = error?.message || '连接测试失败';
    message.error(storageForm.lastTestMessage);
  } finally {
    testingStorage.value = false;
  }
};

const saveStorage = async () => {
  savingStorage.value = true;
  try {
    validateStorageForm();
    const res = await useApiStore().UpdateStorage(storagePayload());
    if (res.code !== 0) throw new Error(res.message || '存储设置保存失败');
    hydratingStorage.value = true;
    Object.assign(storageForm, res.data, { password: '' });
    storageTestOk.value = storageForm.storageType === 0 || Boolean(res.data.lastTestedAt);
    await nextTick();
    hydratingStorage.value = false;
    migrationPreflight.value = null;
    message.success(storageForm.storageType === 2 ? 'OpenList 已通过完整测试并启用' : '本地存储已启用');
    await loadStorageInventory();
  } catch (error: any) {
    hydratingStorage.value = false;
    message.error(error?.message || '存储设置保存失败');
  } finally {
    savingStorage.value = false;
  }
};

const emailPayload = () => ({
  enabled: emailForm.enabled,
  host: emailForm.host.trim(),
  port: emailForm.port,
  securityMode: emailForm.securityMode,
  userName: emailForm.userName.trim(),
  password: emailForm.password,
  fromAddress: emailForm.fromAddress.trim(),
  fromName: emailForm.fromName.trim(),
  recipients: emailForm.recipients.trim(),
});

const getEmailConfig = async () => {
  try {
    const res = await useApiStore().EmailConfig();
    if (res.code === 0) Object.assign(emailForm, res.data, { password: '' });
  } catch (error) {
    console.error('获取邮箱配置失败:', error);
  }
};

const testEmail = async () => {
  testingEmail.value = true;
  try {
    const res = await useApiStore().TestEmailConfig(emailPayload());
    if (res.code !== 0) throw new Error(res.message || '测试邮件发送失败');
    emailForm.lastTestedAt = new Date().toISOString();
    emailForm.lastTestMessage = res.data?.message || '测试邮件发送成功';
    emailForm.hasPassword = emailForm.hasPassword || !!emailForm.password;
    emailForm.password = '';
    message.success(emailForm.lastTestMessage);
  } catch (error: any) {
    emailForm.lastTestMessage = error?.message || '测试邮件发送失败';
    message.error(emailForm.lastTestMessage);
  } finally {
    testingEmail.value = false;
  }
};

const saveEmail = async () => {
  savingEmail.value = true;
  try {
    const res = await useApiStore().UpdateEmailConfig(emailPayload());
    if (res.code !== 0) throw new Error(res.message || '邮箱设置保存失败');
    Object.assign(emailForm, res.data, { password: '' });
    message.success(emailForm.enabled ? '邮箱通知已启用' : '邮箱设置已保存，通知当前关闭');
  } catch (error: any) {
    message.error(error?.message || '邮箱设置保存失败');
  } finally {
    savingEmail.value = false;
  }
};

// 模板字段：结构化数组
const template_options = [
  { label: '{Id} (视频ID)', value: '{Id}' },
  { label: '{VideoTitle} (视频标题)', value: '{VideoTitle}' },
  { label: '{ReleaseTime} (发布时间)', value: '{ReleaseTime}' },
  { label: '{Author} (博主名称)', value: '{Author}' },
  { label: '{FileHash} (文件哈希)', value: '{FileHash}' },
  { label: '{Resolution} (分辨率)', value: '{Resolution}' },
];

// 状态定义
const componentDisabled = ref(true);
const downImgVideo = ref(true);
const isDockerDeployment = ref(false);
const dockerExpansionRoots = ref<string[]>([]);
const selectedDockerExpansionRoots = ref<string[]>([]);
const storageRootsLoading = ref(false);

// 新增：悬浮菜单相关状态
const floatMenuVisible = ref(false);
const importFileInput = ref<HTMLInputElement | null>(null);

//开启或关闭合成视频
const downImageVideoHandler = () => {
  if (formState.DownImageVideo) {
  }
};
// 表单数据结构（包含 FullFollowedTitleTemplate 字段）
interface FormState {
  Cron: string;
  Id: string;
  BatchCount: string;
  DownImageVideo: boolean;
  //UperSaveTogether: boolean;
  UperUseViedoTitle: boolean;
  LogKeepDay: number;
  DownImage: boolean;
  DownMp3: boolean;
  //ImageViedoSaveAlone: boolean;
  FollowedTitleTemplate: string[];
  FollowedTitleSeparator: string;
  FullFollowedTitleTemplate: string;
  AutoDistinct: boolean;
  PriorityLevel: string;
  DownDynamicVideo: boolean;
  MegDynamicVideo: boolean; // 补充原有缺失字段
  KeepDynamicVideo: boolean; // 补充原有缺失字段
  OnlySyncNew: boolean;
  DebugLogEnabled: boolean;
  VideoQuality: number;
  VideoEncoder: number;
  CloseNfo: boolean;
  SkipFileExistenceCheck: boolean;
  StorageExpansionRootsText: string;
  StorageMinFreeSpaceGb: number;
  ActiveCollectStorageRootIndex: number;
  ActiveFavoriteStorageRootIndex: number;
  ActiveFollowedStorageRootIndex: number;
  ActiveMixStorageRootIndex: number;
  ActiveSeriesStorageRootIndex: number;
}

// 表单初始数据
const formState: UnwrapRef<FormState> = reactive({
  Cron: '30',
  Id: '0',
  BatchCount: '10',
  LogKeepDay: 10,
  UperUseViedoTitle: false,
  // UperSaveTogether: false,
  DownImageVideo: false,
  DownMp3: false,
  DownImage: false,
  // ImageViedoSaveAlone: true,
  FollowedTitleTemplate: [],
  FollowedTitleSeparator: '',
  FullFollowedTitleTemplate: '',
  AutoDistinct: false,
  PriorityLevel: '',
  DownDynamicVideo: false,
  MegDynamicVideo: false, // 初始化缺失字段
  KeepDynamicVideo: false, // 初始化缺失字段
  OnlySyncNew: false,
  DebugLogEnabled: true,
  VideoQuality: 0,
  VideoEncoder: 265,
  CloseNfo: false,
  SkipFileExistenceCheck: false,
  StorageExpansionRootsText: '',
  StorageMinFreeSpaceGb: 10,
  ActiveCollectStorageRootIndex: 0,
  ActiveFavoriteStorageRootIndex: 0,
  ActiveFollowedStorageRootIndex: 0,
  ActiveMixStorageRootIndex: 0,
  ActiveSeriesStorageRootIndex: 0,
});

const checkFileExistence = computed({
  get: () => !formState.SkipFileExistenceCheck,
  set: (enabled: boolean) => {
    formState.SkipFileExistenceCheck = !enabled;
  },
});

const expansionRoots = computed(() =>
  isDockerDeployment.value
    ? selectedDockerExpansionRoots.value
    : formState.StorageExpansionRootsText.split(';')
        .map((path) => path.trim())
        .filter((path) => path.length > 0)
);

const loadStorageDeploymentSettings = async () => {
  const api = useApiStore();
  try {
    const cachedVersion = api.getCachedVer();
    const version = cachedVersion?.code === 0 ? cachedVersion : await api.getVer(true);
    isDockerDeployment.value = version?.code === 0 && version.data?.deploy !== 'fnos';

    if (isDockerDeployment.value) {
      storageRootsLoading.value = true;
      const response = await api.apiGetDockerStorageExpansionRoots();
      if (response.code === 0) {
        dockerExpansionRoots.value = response.data || [];
        selectedDockerExpansionRoots.value = selectedDockerExpansionRoots.value.filter((path) =>
          dockerExpansionRoots.value.includes(path)
        );
      } else {
        message.error(response.message || '获取 Docker 扩展目录失败');
      }
    }
  } catch (error) {
    console.error('读取部署类型或 Docker 扩展目录失败:', error);
  } finally {
    storageRootsLoading.value = false;
  }
};

// 实时计算完整模板
const computeFullTemplate = computed(() => {
  return formState.FollowedTitleTemplate.join(formState.FollowedTitleSeparator);
});

// 监听占位符/分隔符变化，实时更新预览
watch(
  [() => [...formState.FollowedTitleTemplate], () => formState.FollowedTitleSeparator],
  () => {
    if (!formState.UperUseViedoTitle) {
      formState.FullFollowedTitleTemplate = computeFullTemplate.value;
    }
  },
  { immediate: true, deep: true }
);

// 监听"标题当文件名"开关变化
watch(
  () => formState.UperUseViedoTitle,
  (isEnabled) => {
    if (isEnabled) {
      formState.FollowedTitleTemplate = [];
      formState.FollowedTitleSeparator = '';
      formState.FullFollowedTitleTemplate = '';
      formRef.value?.clearValidate(['FollowedTitleTemplate', 'FollowedTitleSeparator', 'FullFollowedTitleTemplate']);
    } else {
      formState.FullFollowedTitleTemplate = computeFullTemplate.value;
    }
  },
  { immediate: true }
);

// 表单校验规则
const rules: Record<string, Rule[]> = {
  FollowedTitleSeparator: [{ max: 5, message: '分隔符长度不能超过5个字符', trigger: 'change' }],
  FullFollowedTitleTemplate: [{ max: 200, message: '完整模板字符串长度不能超过200个字符', trigger: 'change' }],
};

// 布局配置
const labelCol = { style: { width: '150px', textAlign: 'right' } };
const wrapperCol = { span: 12 };

// 获取配置数据
const getConfig = () => {
  useApiStore()
    .apiGetConfig()
    .then((res) => {
      if (res.code === 0) {
        const fullTemplate = res.data.FullFollowedTitleTemplate || res.data.followedTitleTemplate || '';
        const parsedTemplateArr = parseTemplateToArr(fullTemplate);

        Object.assign(formState, {
          Cron: String(res.data.cron ?? ''),
          Id: String(res.data.id ?? res.data.Id ?? formState.Id),
          BatchCount: String(res.data.batchCount ?? ''),
          DownImageVideo: res.data.downImageVideo,
          UperUseViedoTitle: res.data.uperUseViedoTitle,
          // UperSaveTogether: res.data.uperSaveTogether,
          LogKeepDay: res.data.logKeepDay,
          DownImage: res.data.downImage,
          DownMp3: res.data.downMp3,
          FollowedTitleTemplate: parsedTemplateArr,
          FollowedTitleSeparator: res.data.followedTitleSeparator || '',
          FullFollowedTitleTemplate: fullTemplate,
          // ImageViedoSaveAlone: res.data.imageViedoSaveAlone,
          AutoDistinct: res.data.autoDistinct,
          PriorityLevel: res.data.priorityLevel,
          DownDynamicVideo: res.data.downDynamicVideo,
          MegDynamicVideo: res.data.megDynamicVideo || false, // 补充赋值
          KeepDynamicVideo: res.data.keepDynamicVideo || false, // 补充赋值
          OnlySyncNew: res.data.onlySyncNew,
          DebugLogEnabled: res.data.debugLogEnabled ?? true,
          VideoQuality: res.data.videoQuality ?? 0,
          VideoEncoder: res.data.videoEncoder ?? 265,
          CloseNfo: res.data.closeNfo,
          SkipFileExistenceCheck: res.data.skipFileExistenceCheck || false,
          StorageExpansionRootsText: (() => {
            try {
              const parsedRoots: unknown = JSON.parse(res.data.storageExpansionRoots || '[]');
              const roots = Array.isArray(parsedRoots)
                ? parsedRoots.filter((path): path is string => typeof path === 'string')
                : [];
              selectedDockerExpansionRoots.value = roots;
              return roots.join('; ');
            } catch {
              return '';
            }
          })(),
          StorageMinFreeSpaceGb: res.data.storageMinFreeSpaceGb ?? 10,
          ActiveCollectStorageRootIndex: res.data.activeCollectStorageRootIndex || 0,
          ActiveFavoriteStorageRootIndex: res.data.activeFavoriteStorageRootIndex || 0,
          ActiveFollowedStorageRootIndex: res.data.activeFollowedStorageRootIndex || 0,
          ActiveMixStorageRootIndex: res.data.activeMixStorageRootIndex || 0,
          ActiveSeriesStorageRootIndex: res.data.activeSeriesStorageRootIndex || 0,
        });

        tagData.value = JSON.parse(res.data.priorityLevel || '[]');
      } else {
        if (res.message.indexOf('401') == -1) {
          message.error(res.message || '获取配置失败', 8);
        } else {
          console.error('获取配置失败:', res);
        }
      }
    })
    .catch((error) => {
      console.error('获取配置失败:', error);
      message.error('获取配置失败，请稍后重试', 8);
    });
};

// 模板字符串 → 占位符数组
const parseTemplateToArr = (templateStr: string | null | undefined) => {
  if (!templateStr || typeof templateStr !== 'string' || templateStr.trim() === '') {
    return [];
  }
  const placeholderReg = /\{[a-zA-Z0-9]+\}/g;
  const matchedPlaceholders = templateStr.match(placeholderReg) || [];
  const validPlaceholderValues = template_options.map((item) => item.value);
  const validPlaceholders = matchedPlaceholders.filter((placeholder) => validPlaceholderValues.includes(placeholder));
  return Array.from(new Set(validPlaceholders));
};

// 拖拽容器 ref
const tagData = ref([
  { id: 1, name: '喜欢的视频', sort: 1 },
  { id: 2, name: '收藏的视频', sort: 2 },
  { id: 3, name: '关注的视频', sort: 3 },
]);

// 重新计算所有 Tag 的 sort 值
const updateTagSort = () => {
  tagData.value.forEach((item, index) => {
    item.sort = index + 1;
  });
};

// 音频列表相关状态
const audioListModalVisible = ref(false); // 弹窗显隐
const audioList = ref<any[]>([]); // 存储接口返回的音频列表
const currentPlayingAudio = ref<HTMLAudioElement | null>(null); // 核心：存储当前正在播放的音频

/**
 * 音频播放互斥处理（核心：同一时间只播放一个音频）
 * @param target 事件目标元素（EventTarget 类型）
 */
const handleAudioPlay = (target: EventTarget | null) => {
  // 1. 校验元素是否存在，且是 HTMLAudioElement 类型
  if (!target || !(target instanceof HTMLAudioElement)) {
    return; // 非音频元素，直接返回，避免报错
  }

  // 2. 此时 target 已被确认是 HTMLAudioElement 类型，可安全操作
  const audioEl = target;
  // 3. 原有互斥逻辑
  if (currentPlayingAudio.value && currentPlayingAudio.value !== audioEl) {
    currentPlayingAudio.value.pause();
  }
  currentPlayingAudio.value = audioEl;
};

/**
 * 检测音频列表：调用mp3List接口并展示弹窗
 */
const checkAudioList = async () => {
  try {
    // 步骤1：打开弹窗前，先暂停上一次可能残留的播放音频
    if (currentPlayingAudio.value) {
      currentPlayingAudio.value.pause();
      currentPlayingAudio.value = null;
    }

    // 步骤2：调用接口获取音频列表
    const res = await useApiStore().mp3List();
    if (res.code === 0) {
      audioList.value = res.data || [];
      audioListModalVisible.value = true;
    } else {
      message.error(res.message || '获取音频列表失败');
    }
  } catch (error) {
    console.error('检测音频列表失败:', error);
    message.error('获取音频列表失败，请稍后重试');
  }
};
/**
 * 关闭音频列表弹窗
 */
const closeAudioListModal = () => {
  audioListModalVisible.value = false;
  // 清理当前播放的音频，避免弹窗关闭后仍在播放或残留实例
  if (currentPlayingAudio.value) {
    currentPlayingAudio.value.pause();
    currentPlayingAudio.value = null;
  }
};
// 组件挂载时获取配置
onMounted(async () => {
  getConfig();
  await loadStorageDeploymentSettings();
  await getStorageConfig();
  await getEmailConfig();
  await loadStorageInventory();
  await loadLatestMigration();

});
const movePriority = (index: number, direction: -1 | 1) => {
  const targetIndex = index + direction;
  if (targetIndex < 0 || targetIndex >= tagData.value.length) return;

  const [item] = tagData.value.splice(index, 1);
  tagData.value.splice(targetIndex, 0, item);
  updateTagSort();
};

const onSubmit = () => {
  const cron = Number(formState.Cron);
  const batchCount = Number(formState.BatchCount);
  if (!/^\d+$/.test(formState.Cron) || !Number.isSafeInteger(cron) || cron < 15 || cron > 2147483647) {
    message.error('同步周期必须是大于等于 15 分钟的整数');
    return;
  }
  if (!/^\d+$/.test(formState.BatchCount) || !Number.isInteger(batchCount) || batchCount < 10 || batchCount > 40) {
    message.error('单次最多下载数量必须是 10 到 40 之间的整数');
    return;
  }

  formRef.value
    ?.validate()
    .then(() => {
      let fullTemplate = '';
      if (!formState.UperUseViedoTitle) {
        fullTemplate = formState.FollowedTitleTemplate.join(formState.FollowedTitleSeparator);
      }

      const submitData = {
        ...toRaw(formState),
        Cron: cron,
        BatchCount: batchCount,
        StorageExpansionRoots: JSON.stringify(expansionRoots.value),
        ActiveCollectStorageRootIndex: Math.min(formState.ActiveCollectStorageRootIndex, expansionRoots.value.length),
        ActiveFavoriteStorageRootIndex: Math.min(formState.ActiveFavoriteStorageRootIndex, expansionRoots.value.length),
        ActiveFollowedStorageRootIndex: Math.min(formState.ActiveFollowedStorageRootIndex, expansionRoots.value.length),
        ActiveMixStorageRootIndex: Math.min(formState.ActiveMixStorageRootIndex, expansionRoots.value.length),
        ActiveSeriesStorageRootIndex: Math.min(formState.ActiveSeriesStorageRootIndex, expansionRoots.value.length),
        FullFollowedTitleTemplate: fullTemplate,
        FollowedTitleTemplate: formState.FollowedTitleTemplate.join(''),
        PriorityLevel: JSON.stringify(tagData.value),
      };

      useApiStore()
        .apiUpdateConfig(submitData)
        .then((res) => {
          if (res.code === 0 && res.data !== false) {
            message.success('修改成功，同步任务将在5-10秒按新配置运行...');
            componentDisabled.value = true;
            getConfig();
          } else {
            message.error(res.message || '更新配置失败', 8);
          }
        })
        .catch((error) => {
          console.error('更新配置失败:', error);
          message.error('修改失败，请稍后重试', 8);
        });
    })
    .catch((error) => {
      console.log('表单校验失败:', error);
      message.error('请检查表单填写是否正确', 8);
    });
};

// 进入编辑模式
const onUpdate = () => {
  componentDisabled.value = false;
};

// 取消编辑
const onCancel = () => {
  componentDisabled.value = true;
  formRef.value?.clearValidate();
  if (!formState.UperUseViedoTitle) {
    formState.FullFollowedTitleTemplate = computeFullTemplate.value;
  }
};

const importOrexportConf = ref<any>(null);
// 导出配置
const exportConfig = () => {
  try {
    useApiStore()
      .ExportConf()
      .then((res) => {
        if (res.code === 0) {
          importOrexportConf.value = res.data;

          const jsonStr = JSON.stringify(importOrexportConf.value, null, 2);
          const blob = new Blob([jsonStr], { type: 'application/json' });

          const url = URL.createObjectURL(blob);
          const a = document.createElement('a');
          a.href = url;
          a.download = `配置及手动关注列表备份_${new Date().getTime()}.json`;
          document.body.appendChild(a);
          a.click();

          document.body.removeChild(a);
          URL.revokeObjectURL(url);

          message.success('导出配置及手动关注列表导出成功');
          floatMenuVisible.value = false;
        }
      })
      .catch((x) => {
        console.error('导出接口请求失败:', x);
      });
  } catch (error) {
    console.error('导出配置及手动关注列表失败:', error);
    message.error('导出配置及手动关注列表失败，请稍后重试');
  }
};

// 触发导入文件选择
const triggerImportFile = () => {
  if (importFileInput.value) {
    importFileInput.value.click();
  }
};

// 处理导入文件
const handleImportFile = (e: Event) => {
  const target = e.target as HTMLInputElement;
  const file = target.files?.[0];

  if (!file) {
    return;
  }

  if (file.type !== 'application/json' && !file.name.endsWith('.json')) {
    message.error('请选择JSON格式的配置文件');
    target.value = '';
    return;
  }

  const reader = new FileReader();
  reader.onload = (event) => {
    try {
      const content = event.target?.result as string;
      const importData = JSON.parse(content);
      useApiStore()
        .ImportConf(importData)
        .then((res) => {
          if (res.code === 0) {
            message.success('配置及手动关注列表导入成功,下次运行会按新的配置规则运行。');
            floatMenuVisible.value = false;
            getConfig();
          } else {
            message.error('配置及手动关注列表导入失败');
          }
        });
    } catch (error) {
      console.error('解析配置文件失败:', error);
      message.error(`配置及手动关注列表导入失败：${(error as Error).message}`);
    } finally {
      target.value = '';
    }
  };

  reader.readAsText(file);
};
const renfo = () => {
  // AntD 确认弹窗：Modal.confirm
  Modal.confirm({
    title: '操作确认', // 弹窗标题
    content:
      '确认要重新生成所有视频的.nfo刮削文件吗？根据视频数量，该操作可能需要较长时间，操作后可查看日志信息，然后进emby查看最新刮削信息。', // 弹窗提示内容
    okText: '确认执行', // 确认按钮文本
    cancelText: '取消', // 取消按钮文本
    iconType: 'warning', // 警告图标（强化提醒效果，防误操作）
    // 用户点击「确认」时触发
    onOk() {
      // 执行原有接口请求逻辑
      useApiStore()
        .Renfo()
        .then((r) => {
          if (r.code == 0) {
            message.success(
              '所有视频将重新生成.nfo刮削文件。根据视频数量，可能需要的时间不同，稍后可以到emby查看最新的刮削信息'
            );
          }
        });
    },
    onCancel() {},
  });
};
</script>

<style lang='less' scoped>
@primary-color: #1890ff;
@text-color: #333;
@border-radius: 4px;

.form-section {
  &:last-child {
    border-bottom: none;
  }
  margin-bottom: 20px;
  padding-bottom: 15px;
  border-bottom: 1px solid #f0f0f0;
}

.section-title {
  font-size: 16px;
  font-weight: 600;
  color: #172033;
  margin-bottom: 15px;
  padding: 0;
}

.section-heading {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
  margin-bottom: 16px;
}

.section-heading h3 {
  margin: 0 0 5px;
  color: #172033;
  font-size: 18px;
  font-weight: 650;
}

.section-heading p {
  max-width: 72ch;
  margin: 0;
  color: #667085;
  line-height: 1.6;
}

.storage-alert {
  margin-bottom: 18px;
}

.storage-warning {
  margin-left: 10px;
  color: #fa8c16;
}

.storage-actions {
  padding-left: 150px;
}

.storage-mode-selector :deep(.ant-radio-button-wrapper) {
  min-height: 40px;
  padding-inline: 18px;
  line-height: 38px;
}

.path-flow {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 1px;
  margin: 4px 0 20px 150px;
  overflow: hidden;
  border-radius: 14px;
  background: #e8e5f1;
}

.path-flow > div {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: 5px;
  padding: 14px;
  background: #f8f7fb;
}

.path-flow strong {
  color: #3b2460;
  font-size: 14px;
}

.path-flow span,
.field-help {
  color: #667085;
  font-size: 13px;
  line-height: 1.55;
  overflow-wrap: anywhere;
}

.field-help {
  margin-top: 6px;
}

.path-input-row {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 8px;
  width: 100%;
}

.connection-state {
  display: flex;
  min-width: 0;
  align-items: center;
  gap: 8px;
  color: #667085;
  line-height: 1.5;
}

.connection-state span {
  min-width: 0;
  overflow-wrap: anywhere;
}

.connection-state.ok span {
  color: #237804;
}

.directory-browser__path {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr);
  align-items: center;
  gap: 10px;
  margin-bottom: 14px;
}

.directory-browser__path code {
  min-width: 0;
  overflow: hidden;
  padding: 7px 9px;
  border-radius: 8px;
  background: #f4f5f7;
  color: #344054;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.directory-browser__list {
  display: grid;
  gap: 6px;
  max-height: min(52vh, 440px);
  overflow-y: auto;
}

.directory-browser__list button {
  display: flex;
  min-width: 0;
  min-height: 44px;
  align-items: center;
  gap: 10px;
  padding: 9px 11px;
  border: 0;
  border-radius: 10px;
  background: #f7f7fa;
  color: #2d3342;
  cursor: pointer;
  text-align: left;
}

.directory-browser__list button:hover,
.directory-browser__list button:focus-visible {
  background: #f0eafa;
  color: #531dab;
  outline: 2px solid #b37feb;
  outline-offset: 1px;
}

.directory-browser__list span {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.migration-toolbar__primary,
.migration-toolbar__secondary {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

.migration-toolbar__secondary {
  margin-top: 8px;
}

.concurrency-control {
  display: flex;
  align-items: center;
  gap: 7px;
  color: #475467;
}

.concurrency-control :deep(.ant-select) {
  width: 82px;
}

.email-server-row {
  display: grid;
  grid-template-columns: minmax(180px, 1fr) 110px minmax(180px, 240px);
  gap: 10px;
  width: 100%;
}

@media (max-width: 767px) {
  :deep(.ant-card-body) {
    padding: 0 !important;
  }

  .form-section {
    margin-bottom: 10px;
    padding: 14px;
    border: 1px solid var(--mobile-border, #e5e7eb);
    border-radius: 16px;
    background: var(--mobile-card, #fff);
    box-shadow: 0 6px 20px rgba(15, 23, 42, 0.05);
  }

  .section-title {
    margin-bottom: 14px;
    padding: 0;
    font-size: 16px;
  }

  .section-heading {
    flex-direction: column;
    gap: 9px;
  }

  :deep(.ant-form) {
    padding-bottom: 82px;
  }

  :deep(.ant-form-item) {
    display: block;
  }

  :deep(.ant-form-item-label) {
    width: 100% !important;
    text-align: left !important;
    padding-bottom: 4px;
  }

  :deep(.ant-form-item-control),
  :deep(.ant-form-item-control-wrapper) {
    width: 100%;
    max-width: none;
  }

  :deep(.ant-input),
  :deep(.ant-input-affix-wrapper),
  :deep(.ant-select),
  :deep(.ant-input-number) {
    width: 100% !important;
  }

  :deep(.ant-input),
  :deep(.ant-input-affix-wrapper input),
  :deep(.ant-select-selection-search-input),
  :deep(.ant-input-number-input) {
    font-size: 16px !important;
  }

  .storage-actions {
    padding-left: 0;
  }

  .config-float-btn-container {
    right: 14px;
    bottom: 150px;
    z-index: 800;
    width: 48px;
  }

  .main-float-btn {
    width: 48px;
    height: 48px;
  }

  .sub-float-btn {
    width: 44px;
    height: 44px;
  }

  .config-float-btn-container:not(.open) .sub-float-btn {
    pointer-events: none;
  }

  .form-actions {
    position: fixed;
    z-index: 800;
    right: 10px;
    bottom: calc(70px + env(safe-area-inset-bottom));
    left: 10px;
    margin: 0 !important;
    padding: 8px !important;
    border: 1px solid var(--mobile-border, #e5e7eb);
    border-radius: 16px;
    background: var(--mobile-card, rgba(255, 255, 255, 0.96));
    box-shadow: 0 10px 28px rgba(15, 23, 42, 0.14);
    backdrop-filter: blur(14px);
  }

  .form-actions :deep(.ant-form-item-control-input-content),
  .form-actions :deep(.ant-space) {
    display: grid;
    grid-auto-flow: column;
    grid-auto-columns: 1fr;
    width: 100%;
  }

  .form-actions :deep(.ant-space-item),
  .form-actions :deep(.ant-btn) {
    width: 100%;
  }

  .migration-toolbar__primary,
  .migration-toolbar__secondary {
    display: grid;
    grid-template-columns: minmax(0, 1fr);
    width: 100%;
  }

  .migration-toolbar :deep(.ant-btn),
  .migration-toolbar :deep(a),
  .migration-toolbar :deep(a .ant-btn) {
    width: 100%;
  }

  .concurrency-control {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr);
    min-height: 44px;
  }

  .concurrency-control :deep(.ant-select) {
    width: 100% !important;
  }

  .path-flow {
    grid-template-columns: minmax(0, 1fr);
    margin: 0 0 18px;
  }

  .path-input-row {
    grid-template-columns: minmax(0, 1fr);
  }

  .connection-state {
    align-items: flex-start;
    flex-direction: column;
  }

  .storage-mode-selector {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    width: 100%;
  }

  .storage-mode-selector :deep(.ant-radio-button-wrapper) {
    width: 100%;
    padding-inline: 8px;
    text-align: center;
  }

  .storage-actions :deep(.ant-space),
  .storage-actions :deep(.ant-space-item),
  .storage-actions :deep(.ant-btn) {
    width: 100%;
  }

  .migration-task-head,
  .migration-list-tools {
    align-items: stretch;
    flex-direction: column;
  }
}

.ant-form-item {
  margin-bottom: 18px;
}

.ant-radio-button-wrapper-disabled.ant-radio-button-wrapper-checked {
  color: rgb(164 158 158) !important;
  background-color: #e6e6e6 !important;
}

.ant-form-item-label {
  text-align: left !important;
}

// 统一提醒文字样式
:deep(.flex.items-start.mt-1.text-sm.text-gray-500) {
  line-height: 1.6;
  white-space: normal;
}

// 禁用输入框样式优化
:deep(.ant-input-disabled) {
  color: #666 !important;
}

// 模板选择器选项样式优化
:deep(.ant-select-item-option-content) {
  display: flex;
  align-items: center;
}

// 提示信息中的强调文本样式
:deep(.text-gray-700) {
  color: #444 !important;
  font-weight: 500;
}

/* 拖拽容器样式 */
.tag-drag-container {
  position: relative;
  overflow: visible !important;
}

/* Tag 列表布局（换行显示） */
.tag-list {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
}

/* 拖拽中的 Tag 占位样式 */
.tag-ghost {
  opacity: 0.5;
  background-color: #e6f7ff !important;
  border-color: #91d5ff !important;
}

/* 拖拽手柄样式优化 */
.drag-handle {
  font-size: 14px;
  color: #666;
  user-select: none;
}

.drag-handle:hover {
  color: #1890ff;
}

/* Tag  hover 效果 */
.sortable-tag {
  transition: all 0.2s;
}

.sortable-tag:hover {
  transform: translateY(-1px);
  box-shadow: 0 2px 8px rgba(0, 0, 0, 0.1);
}

// 悬浮按钮容器
.config-float-btn-container {
  position: fixed;
  right: 30px;
  bottom: 100px;
  z-index: 1000;
  width: 60px;
  height: auto;

  &:hover {
    cursor: default;
  }
}

// 子按钮容器
.float-sub-btn-wrapper {
  position: absolute;
  bottom: 70px;
  left: 50%;
  transform: translateX(-50%);
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 8px;
}

// 主按钮样式
.main-float-btn {
  width: 60px;
  height: 60px;
  font-size: 20px;
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.15);
  transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1);

  &:hover {
    transform: scale(1.05);
  }
}

// 子按钮样式
.sub-float-btn {
  width: 50px;
  height: 50px;
  font-size: 16px;
  box-shadow: 0 2px 8px rgba(0, 0, 0, 0.1);
  opacity: 0;
  transform: translateY(10px) scale(0.9);
  transition: all 0.4s cubic-bezier(0.4, 0, 0.2, 1);

  &.export-btn {
    transition-delay: 0.08s;
  }

  &.import-btn {
    transition-delay: 0.16s;
  }
}

.config-float-btn-container:hover .sub-float-btn {
  opacity: 1;
  transform: translateY(0) scale(1);
}

.config-float-btn-container.open .sub-float-btn {
  opacity: 1;
  transform: translateY(0) scale(1);
}

// 隐藏文件导入输入框
.import-file-input {
  display: none;
}

// 修复子按钮tooltip层级
:deep(.ant-tooltip) {
  z-index: 1001 !important;
}

// 上传组件样式适配
:deep(.ant-upload) {
  display: inline-block;
}

:deep(.ant-upload.ant-upload-select) {
  display: inline-block;
}
// 音频列表弹窗样式优化
:deep(.audio-list-container .ant-list) {
  .ant-list-item {
    padding: 12px 16px;
    &:hover {
      background-color: #fafafa;
    }
  }

  .ant-list-item-meta-title {
    font-weight: 500;
    color: #333;
  }
}

// 检测按钮样式
.audio-check-wrapper {
  padding: 8px 0;
}

// 右上角悬浮按钮容器
.top-right-float-btn-container {
  position: fixed;
  top: 100px; // 距离顶部间距
  right: 30px; // 距离右侧间距（与现有底部按钮对齐）
  z-index: 1000; // 保证悬浮在最上层
}

// 右上角悬浮按钮样式
.top-right-float-btn {
  width: 56px;
  height: 56px;
  font-size: 18px;
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.1);
  opacity: 0.6; // 默认半透明（0-1之间，0.6为适中的半透明效果）
  transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1); // 平滑过渡动画

  // 鼠标悬浮时：移除半透明，轻微放大增强交互感
  &:hover {
    opacity: 1; // 移除半透明，完全不透明
    transform: scale(1.05); // 轻微放大，提升交互体验（可选，可删除）
    box-shadow: 0 6px 16px rgba(0, 0, 0, 0.15); // 悬浮时阴影加深（可选，可删除）
  }
}

// 原生音频播放器样式优化
.native-audio-player {
  width: 200px; // 固定宽度，适配列表布局
  height: 32px; // 统一高度，与列表项对齐
  outline: none; // 移除聚焦轮廓
  border: 1px solid #d9d9d9; // 添边框，与AntD风格统一
  border-radius: 4px; // 圆角，与AntD风格统一
  background-color: #fafafa; // 浅背景色，提升质感

  // 优化播放器内部控件样式（部分浏览器支持）
  &::-webkit-media-controls {
    background-color: #fafafa;
  }

  // 悬浮效果
  &:hover {
    border-color: #1890ff; // 悬浮时边框变主色，提升交互感
    box-shadow: 0 0 0 2px rgba(24, 144, 255, 0.1); // 轻微发光效果
  }
}

// 音频列表项适配，保证播放器与内容对齐
:deep(.ant-list-item-actions) {
  display: flex;
  align-items: center;
  padding-right: 8px;
}

.migration-toolbar,
.migration-summary,
.migration-task {
  margin-top: 14px;
}

.storage-inventory {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
  gap: 10px;
  margin: 14px 0 10px;
}

.storage-inventory > div {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: 4px;
  padding: 12px;
  border: 1px solid #e8e8e8;
  border-radius: 10px;
  background: #fff;
}

.storage-inventory span,
.storage-inventory small { color: #64748b; }
.storage-inventory strong { font-size: 22px; line-height: 1.2; }
.storage-inventory .danger strong { color: #cf1322; }
.storage-inventory-actions { margin: 8px 0 12px; text-align: right; }

.migration-message {
  margin-top: 8px;
}

.migration-task {
  padding: 14px;
  border: 1px solid #e8e8e8;
  border-radius: 8px;
  background: #fff;
}

.migration-task-head,
.migration-counts,
.migration-list-tools,
.migration-item-main {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}

.migration-task-id {
  color: #999;
  font-size: 12px;
  word-break: break-all;
}

.migration-counts {
  justify-content: flex-start;
  flex-wrap: wrap;
  margin: 12px 0;
  color: #555;
}

.migration-current,
.migration-path {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.migration-actions,
.migration-list-tools,
.migration-list,
.migration-list + :deep(.ant-pagination) {
  margin-top: 12px;
}

.migration-item {
  width: 100%;
  min-width: 0;
}

.migration-item-main {
  justify-content: flex-start;
}

.migration-path {
  min-width: 0;
  color: #555;
}

.migration-error,
.migration-warning {
  margin-top: 6px;
  white-space: normal;
  word-break: break-word;
}

.migration-error { color: #cf1322; }
.migration-warning { color: #d48806; }

@media (max-width: 576px) {
  .migration-task { padding: 10px; }
  .migration-task-head { align-items: flex-start; }
  .migration-task-id { display: block; margin-top: 5px; }
  .migration-item-main { align-items: flex-start; }
  .migration-path { white-space: normal; word-break: break-all; }
}

@media (max-width: 767px) {
  .storage-inventory { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .storage-inventory > div { padding: 10px; border-radius: 12px; }
  .migration-task-head,
  .migration-list-tools {
    align-items: stretch;
    flex-direction: column;
  }

  .migration-task {
    border-color: var(--mobile-border, #e8e8e8);
    border-radius: 14px;
    background: var(--mobile-card, #fff);
  }

  .email-server-row {
    grid-template-columns: 1fr;
  }

  .storage-actions {
    padding-left: 0;
  }
}
</style>
