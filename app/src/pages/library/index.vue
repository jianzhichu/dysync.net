<template>
  <div class="library-page">
    <div class="library-head">
      <div>
        <h2>视频管理</h2>
        <p>先看清单，确认后再动文件与记录；每一步都会写操作日志，删除只进回收站，可恢复。批量操作前自动等待同步任务结束并备份数据库。</p>
      </div>
      <a-space>
        <a-button :loading="loadingOverview" @click="refreshAll">刷新概览</a-button>
        <a-button type="primary" :loading="isTaskRunning('health_check')" @click="startHealthCheck">视频体检</a-button>
      </a-space>
    </div>

    <div class="stat-row">
      <div class="stat-card"><span>作品记录</span><b>{{ overview.videoCount ?? '-' }}</b></div>
      <div class="stat-card"><span>作者数</span><b>{{ overview.authorCount ?? '-' }}</b></div>
      <div class="stat-card warn"><span>文件缺失</span><b>{{ overview.missingCount ?? '-' }}</b></div>
      <div class="stat-card"><span>待确认改名</span><b>{{ overview.renameCandidateCount ?? '-' }}</b></div>
      <div class="stat-card"><span>记录占用</span><b>{{ formatSize(overview.totalSize) }}</b></div>
    </div>

    <div class="rule-bar">
      <div class="rule-item">
        <span>存储</span>
        <b>{{ storageSummary }}</b>
      </div>
      <div class="rule-item">
        <span>目录结构</span>
        <b>{{ layoutText[settings.layout] || settings.layout || '按作者' }}</b>
      </div>
      <div class="rule-item">
        <span>文件夹模板</span>
        <b>{{ settings.folderNameTemplate || '{title}' }}</b>
      </div>
      <div class="rule-item">
        <span>文件名模板</span>
        <b>{{ settings.systemFileNameTemplate || '未设置（按视频ID）' }}</b>
      </div>
      <div class="rule-item">
        <span>备注名命名</span>
        <b>{{ settings.preferRemarkForNaming ? '优先' : '不用' }}</b>
      </div>
      <div class="rule-links">
        <a-button type="link" size="small" @click="goSetting('storage', 'unified-root')">修改存储位置</a-button>
        <a-button type="link" size="small" @click="goSetting('naming', 'folder-template')">修改命名规则</a-button>
      </div>
    </div>

    <div v-if="runningTaskList.length" class="task-bar">
      <div v-for="task in runningTaskList" :key="task.id" class="task-line">
        <a-tag :color="taskStatusColor(task.status, task.paused)">{{ taskStatusText(task) }}</a-tag>
        <span class="task-title">{{ task.title }}</span>
        <span v-if="task.total > 0" class="task-progress">{{ task.done }} / {{ task.total }}</span>
        <span class="task-msg">{{ task.message }}</span>
        <span class="task-actions">
          <a-button v-if="!task.paused" size="small" @click="taskAction(task, 'pause')">暂停</a-button>
          <a-button v-else size="small" @click="taskAction(task, 'resume')">继续</a-button>
          <a-button size="small" danger @click="taskAction(task, 'stop')">停止</a-button>
        </span>
      </div>
    </div>

    <a-tabs v-model:activeKey="activeTab" @change="onTabChange">
      <!-- 视频列表 -->
      <a-tab-pane key="videos" tab="视频列表">
        <div class="toolbar">
          <a-input
            v-model:value="filters.keyword"
            allow-clear
            placeholder="标题 / 作者 / 备注名 / 作品ID"
            style="width: 240px"
            @pressEnter="queryVideos(1)"
          />
          <a-select v-model:value="filters.type" style="width: 130px">
            <a-select-option value="">全部来源</a-select-option>
            <a-select-option value="dy_collects">收藏</a-select-option>
            <a-select-option value="dy_favorite">喜欢</a-select-option>
            <a-select-option value="dy_follows">关注</a-select-option>
            <a-select-option value="dy_mix">合集</a-select-option>
            <a-select-option value="dy_series">短剧</a-select-option>
          </a-select>
          <a-input v-model:value="filters.dateFrom" allow-clear placeholder="发布起 YYYY-MM-DD" style="width: 150px" />
          <a-input v-model:value="filters.dateTo" allow-clear placeholder="发布止 YYYY-MM-DD" style="width: 150px" />
          <a-checkbox v-model:checked="filters.onlyMissing">只看缺失</a-checkbox>
          <a-select v-model:value="filters.sortBy" style="width: 130px" @change="queryVideos(1)">
            <a-select-option value="createTime">按发布时间</a-select-option>
            <a-select-option value="size">按文件大小</a-select-option>
            <a-select-option value="title">按标题</a-select-option>
          </a-select>
          <a-select v-model:value="filters.sortDesc" style="width: 96px" @change="queryVideos(1)">
            <a-select-option :value="true">降序</a-select-option>
            <a-select-option :value="false">升序</a-select-option>
          </a-select>
          <a-button :loading="querying" @click="queryVideos(1)">查询</a-button>
          <a-radio-group v-model:value="viewMode" button-style="solid" size="small">
            <a-radio-button value="table">表格</a-radio-button>
            <a-radio-button value="wall">视频墙</a-radio-button>
          </a-radio-group>
          <a-button size="small" @click="selectCurrentPage">全选本页</a-button>
          <a-button size="small" :disabled="!selection.length" @click="selection = []">清空选择</a-button>
          <a-popconfirm
            :title="'确认删除选中的 ' + selection.length + ' 条作品？目录会移到回收站，可恢复。执行前会自动等待同步任务结束并备份数据库。'"
            ok-text="删除"
            cancel-text="取消"
            :disabled="!selection.length"
            @confirm="batchDelete"
          >
            <a-button danger :disabled="!selection.length" :loading="isTaskRunning('batch_delete')">
              删除选中（{{ selection.length }}）
            </a-button>
          </a-popconfirm>
        </div>
        <div class="toolbar-tip">
          点击标题或视频卡片打开播放器，支持上一条/下一条、自动连播、倍速与静音；默认自动播下一条、1x、静音，偏好会保存到服务端。
        </div>

        <template v-if="viewMode === 'table'">
          <a-table
            class="library-table"
            :columns="videoColumns"
            :data-source="videoPage.items || []"
            :loading="querying"
            row-key="videoId"
            size="small"
            :row-selection="{ selectedRowKeys: selection, onChange: onSelectChange, preserveSelectedRowKeys: true }"
            :pagination="videoPagination"
            @change="onVideoTableChange"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'title'">
                <a class="play-link" @click="openPlayerById(record.videoId)">{{ record.title || record.awemeId || '无标题' }}</a>
              </template>
              <template v-else-if="column.key === 'author'">
                {{ record.authorDisplay || record.author || '—' }}
              </template>
              <template v-else-if="column.key === 'type'">
                {{ record.typeName || videoTypeText[record.type] || record.type }}
              </template>
              <template v-else-if="column.key === 'createTime'">{{ formatTime(record.createTime) }}</template>
              <template v-else-if="column.key === 'fileSize'">{{ formatSize(record.fileSize) }}</template>
              <template v-else-if="column.key === 'status'">
                <a-tag :color="record.missing ? 'red' : 'green'">{{ record.missing ? '缺失' : '正常' }}</a-tag>
              </template>
              <template v-else-if="column.key === 'action'">
                <a-button size="small" type="link" @click.stop="openPlayerById(record.videoId)">播放</a-button>
              </template>
            </template>
          </a-table>
        </template>

        <template v-else>
          <div class="video-wall">
            <div
              v-for="(item, index) in videoPage.items || []"
              :key="item.videoId"
              class="wall-card"
              :class="{ selected: selection.includes(item.videoId) }"
            >
              <div class="wall-cover" @click="openPlayer(index)">
                <img :src="coverUrl(item.videoId)" alt="" loading="lazy" @error="hideImage" />
                <span class="wall-play">播放</span>
                <span class="wall-check" @click.stop>
                  <a-checkbox :checked="selection.includes(item.videoId)" @change="toggleSelect(item.videoId)" />
                </span>
              </div>
              <div class="wall-info">
                <div class="wall-title" :title="item.title">{{ item.title || item.awemeId || '无标题' }}</div>
                <div class="wall-meta">{{ item.authorDisplay || item.author || '—' }}</div>
                <div class="wall-meta">
                  {{ item.typeName || videoTypeText[item.type] || item.type }} · {{ item.resolution || '未知分辨率' }} · {{ formatTime(item.createTime).slice(0, 10) }}
                </div>
              </div>
            </div>
            <a-empty v-if="!(videoPage.items || []).length && !querying" description="没有符合条件的视频" style="grid-column: 1 / -1" />
          </div>
          <div class="pager">
            <span>共 {{ videoPage.total || 0 }} 条，第 {{ filters.pageIndex }} / {{ totalPages }} 页</span>
            <a-button size="small" :disabled="filters.pageIndex <= 1" @click="queryVideos(filters.pageIndex - 1)">上一页</a-button>
            <a-button size="small" :disabled="filters.pageIndex >= totalPages" @click="queryVideos(filters.pageIndex + 1)">下一页</a-button>
            <a-select v-model:value="filters.pageSize" size="small" style="width: 110px" @change="queryVideos(1)">
              <a-select-option :value="20">20 条/页</a-select-option>
              <a-select-option :value="40">40 条/页</a-select-option>
              <a-select-option :value="60">60 条/页</a-select-option>
            </a-select>
          </div>
        </template>
      </a-tab-pane>

      <!-- 整理迁移 -->
      <a-tab-pane key="organize" tab="整理迁移">
        <a-alert
          type="info"
          show-icon
          message="整理只涉及收藏、喜欢、关注三类；合集、短剧与自定义作者目录不自动迁移。规则/模板变化必须先预览、确认后执行，执行前自动等待同步任务结束并备份数据库，可在同一页按批次回滚。"
        />

        <div class="section-card">
          <div class="section-head">
            <b>作者改名</b>
            <span class="form-tip">同一作者 ID 下出现过多个昵称时在这里统一；支持多选与一键全部统一，只改作者目录，不改作品文件夹名。</span>
          </div>
          <div class="toolbar">
            <a-button :loading="loadingRenames" @click="loadRenames">刷新改名列表</a-button>
            <a-button type="primary" :disabled="!selectedAuthors.length" :loading="batchRenaming" @click="applySelectedAuthors">
              统一选中（{{ selectedAuthors.length }}）
            </a-button>
            <a-button danger :disabled="!renameRows.length" :loading="batchRenaming" @click="applyAllAuthors">
              一键全部统一（{{ renameRows.length }}）
            </a-button>
          </div>
          <a-table
            class="library-table"
            :columns="renameColumns"
            :data-source="renameRows"
            :loading="loadingRenames"
            :pagination="{ pageSize: 10 }"
            row-key="authorId"
            size="small"
            :row-selection="{ selectedRowKeys: selectedAuthors, onChange: onAuthorSelectChange, preserveSelectedRowKeys: true }"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'previousNames'">
                {{ (record.previousNames || []).join('、') || '无' }}
              </template>
              <template v-else-if="column.key === 'lastSyncTime'">
                {{ formatTime(record.lastSyncTime) }}
              </template>
              <template v-else-if="column.key === 'action'">
                <a-popconfirm
                  :title="'把所有作品统一为「' + record.currentName + '」，并把该作者目录改成新名字？'"
                  ok-text="确认"
                  cancel-text="取消"
                  @confirm="applyAuthorRename(record)"
                >
                  <a-button type="primary" size="small" :loading="applyingAuthor === record.authorId">
                    统一并改目录
                  </a-button>
                </a-popconfirm>
              </template>
            </template>
          </a-table>
        </div>

        <div class="section-card">
          <div class="section-head">
            <b>整理计划</b>
            <span class="form-tip">目标结构仅本次生效；默认结构与命名模板在「系统配置」维护，此处只读取摘要。</span>
          </div>
          <div v-if="organizeAuthorId" class="form-row">
            <a-tag color="blue">仅整理作者：{{ organizeAuthorName || organizeAuthorId }}</a-tag>
            <a-button size="small" @click="clearOrganizeAuthor">清除作者筛选</a-button>
          </div>
          <div class="form-row">
            <span class="form-label">目标结构</span>
            <a-radio-group v-model:value="planForm.mode">
              <a-radio value="author">按作者建子目录</a-radio>
              <a-radio value="month">按发布年月建子目录</a-radio>
              <a-radio value="flat">全部平铺到根目录</a-radio>
            </a-radio-group>
            <span class="form-tip">默认来自系统配置，可在本次临时改选；统一下载根开启时目标固定为统一根</span>
            <a-button type="link" size="small" @click="goSetting('storage', 'unified-root')">去改默认结构</a-button>
          </div>
          <div class="form-row">
            <span class="form-label">文件夹模板</span>
            <a-tag>{{ settings.folderNameTemplate || '{title}' }}</a-tag>
            <a-button type="link" size="small" @click="goSetting('naming', 'folder-template')">修改命名规则</a-button>
            <span class="form-tip">作品目录按此模板渲染；同名冲突自动追加 _作品ID</span>
          </div>
          <div class="form-row">
            <span class="form-label">文件名规则</span>
            <a-checkbox v-model:checked="planForm.useSystemFileNameTemplate">沿用系统命名规则</a-checkbox>
            <a-tag v-if="planForm.useSystemFileNameTemplate">
              {{ settings.systemFileNameTemplate || '（系统未设置标题模板，不改文件名）' }}
            </a-tag>
            <a-input
              v-else
              v-model:value="planForm.fileNameTemplate"
              allow-clear
              placeholder="留空表示不改文件名，例如 {author}-{title}-{resolution}"
              style="max-width: 420px"
            />
            <span class="form-tip">变量：{author} {remark} {title} {id} {date} {year} {month} {resolution}</span>
          </div>
          <div class="form-row">
            <a-space wrap>
              <a-button :loading="planning" @click="loadPlan">生成预览</a-button>
              <a-popconfirm
                :title="'确认执行这 ' + (plan?.readyCount || 0) + ' 条调整？将真实移动目录、重命名文件并更新数据库；执行前会自动等待同步任务结束并备份数据库。'"
                ok-text="执行"
                cancel-text="取消"
                :disabled="!plan || plan.readyCount === 0"
                @confirm="applyPlan"
              >
                <a-button type="primary" :disabled="!plan || plan.readyCount === 0" :loading="applying">
                  执行调整（{{ plan?.readyCount || 0 }}）
                </a-button>
              </a-popconfirm>
              <a-input v-model:value="rollbackBatchId" allow-clear placeholder="填入批次号可回滚" style="width: 240px" />
              <a-button :disabled="!rollbackBatchId" :loading="rollingBack" @click="rollback">回滚该批次</a-button>
              <a-popconfirm
                v-if="settings.unifiedRootEnabled"
                title="按当前设置把收藏、喜欢、关注的历史文件整理到统一根？任务在后台运行，可暂停/继续/停止。"
                ok-text="开始迁移"
                cancel-text="取消"
                @confirm="startMigrate"
              >
                <a-button :loading="isTaskRunning('migrate')">迁移历史文件到统一根</a-button>
              </a-popconfirm>
            </a-space>
          </div>
          <div v-if="plan" class="plan-summary">
            共 {{ plan.total }} 条：可执行 {{ plan.readyCount }}，无需调整 {{ plan.unchangedCount }}，跳过 {{ plan.skipCount }}
            <span v-if="plan.folderNameTemplate" class="batch-tip">文件夹模板：{{ plan.folderNameTemplate }}</span>
            <span v-if="lastBatchId" class="batch-tip">上次执行批次：{{ lastBatchId }}</span>
          </div>
          <a-table
            class="library-table"
            :columns="planColumns"
            :data-source="plan?.items || []"
            :pagination="{ pageSize: 20 }"
            row-key="videoId"
            size="small"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'status'">
                <a-tag :color="record.status === 'ready' ? 'blue' : record.status === 'skip' ? 'orange' : 'default'">
                  {{ planStatusText[record.status] || record.status }}
                </a-tag>
              </template>
              <template v-else-if="column.key === 'newName'">
                {{ fileNameOf(record.newVideoPath) || '—' }}
              </template>
            </template>
          </a-table>
        </div>
      </a-tab-pane>

      <!-- 清理删除 -->
      <a-tab-pane key="clean" tab="清理删除">
        <div class="section-card">
          <div class="section-head">
            <b>重复清理</b>
            <span class="form-tip">清理不物理删除：目录移到回收站（.library_recycle，带 .nomedia），删除记录并登记抑制，避免下次同步重新下载。</span>
          </div>
          <a-alert
            type="warning"
            show-icon
            message="重复分三层：同一作品 ID 多条记录、不同作品但文件内容完全一致（SHA-256）、可选画面相似判定。扫描可暂停/继续/停止，停止后保留已扫出的结果；目录被多个作品共用或与保留项同目录的行会自动跳过。"
            style="margin-bottom: 10px"
          />
          <div class="toolbar">
            <a-button type="primary" :loading="isTaskRunning('duplicate_scan')" @click="scanDuplicates">扫描重复</a-button>
            <a-checkbox v-model:checked="scanDeep">包含画面相似判定（较慢，依赖 ffmpeg，默认不勾选）</a-checkbox>
            <a-button danger :disabled="!duplicateGroups.length" :loading="cleaning" @click="confirmCleanAll">
              清理全部组的非保留项
            </a-button>
            <span v-if="duplicateScan" class="form-tip">
              扫描 {{ duplicateScan.scannedVideos }} 条，哈希 {{ duplicateScan.hashedVideos }} 条，缺失 {{ duplicateScan.missingVideos }} 条，
              重复 {{ duplicateScan.groupCount }} 组，可释放约 {{ formatSize(duplicateScan.reclaimableBytes) }}
            </span>
          </div>
          <a-alert v-if="duplicateScan?.warning" type="warning" show-icon :message="duplicateScan.warning" />
          <div v-for="group in duplicateGroups" :key="group.key" class="dup-group">
            <div class="dup-head">
              <a-tag :color="group.level === 'aweme_id' ? 'blue' : group.level === 'sha256' ? 'purple' : 'cyan'">
                {{ levelText[group.level] || group.level }}
              </a-tag>
              <span class="dup-reason">{{ group.reason }}</span>
            </div>
            <div class="dup-items">
              <label v-for="it in group.items" :key="it.videoId" class="dup-item">
                <input
                  type="radio"
                  :name="group.key"
                  :checked="keepSelections[group.key] === it.videoId"
                  @change="keepSelections[group.key] = it.videoId"
                />
                <span class="dup-title">{{ it.title || it.awemeId }}</span>
                <span class="dup-meta">{{ it.author }} · {{ it.type }} · {{ it.resolution || '未知分辨率' }} · {{ formatSize(it.fileSize) }}</span>
                <span class="dup-detail">{{ it.detail || '' }}</span>
                <span class="dup-path">{{ it.folder }}</span>
                <span v-if="it.missing" class="dup-missing">文件缺失</span>
                <span v-if="keepSelections[group.key] === it.videoId" class="dup-keep">保留</span>
              </label>
            </div>
          </div>
          <a-empty v-if="duplicateScan && !duplicateGroups.length" description="未发现重复" />
        </div>

        <div class="section-card">
          <div class="section-head">
            <b>缺失文件清理</b>
            <span class="form-tip">缺失记录指数据库里有、磁盘上找不到视频文件的记录。清理只删除记录并写抑制（避免重新下载），不移动任何文件；已清理记录可在回收站等文件恢复后一键匹配恢复。</span>
          </div>
          <div class="toolbar">
            <a-button :loading="scanningMissing" @click="scanMissing">扫描缺失记录</a-button>
            <a-button
              danger
              :disabled="!missingScan || missingScan.missingCount === 0 || missingScan.blocked"
              :loading="isTaskRunning('clean_missing')"
              @click="confirmCleanMissing"
            >
              清理缺失记录（{{ missingScan?.missingCount || 0 }}）
            </a-button>
            <a-checkbox v-model:checked="missingScanIncludeRestored" @change="scanMissing">同时查看已恢复的</a-checkbox>
          </div>
          <a-alert v-if="missingScan?.blocked" type="error" show-icon :message="missingScan.blockReason" />
          <div v-if="missingScan && !missingScan.blocked && missingScan.missingCount > 0" class="plan-summary">
            共 {{ missingScan.totalVideos }} 条记录，缺失 {{ missingScan.missingCount }} 条（{{ Math.round((missingScan.ratio || 0) * 100) }}%），其中无保存路径 {{ missingScan.blankPathCount }} 条
          </div>
          <div v-if="missingScan?.rootStates?.length" class="root-states">
            <a-tag v-for="r in missingScan.rootStates" :key="r.root" :color="r.exists && r.hasEntries ? 'green' : 'red'">
              {{ r.type }}：{{ r.root }} · {{ r.exists ? (r.hasEntries ? (r.writable ? '可用' : '不可写') : '空目录') : '不存在' }}
            </a-tag>
          </div>
          <a-table
            class="library-table"
            :columns="missingColumns"
            :data-source="missingScan?.items || []"
            :pagination="{ pageSize: 10 }"
            row-key="videoId"
            size="small"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'createTime'">{{ formatTime(record.createTime) }}</template>
              <template v-else-if="column.key === 'fileSize'">{{ formatSize(record.fileSize) }}</template>
              <template v-else-if="column.key === 'folder'">
                <span class="dup-path">{{ record.folder || '（空）' }}</span>
              </template>
            </template>
          </a-table>
        </div>
      </a-tab-pane>

      <!-- 回收站 -->
      <a-tab-pane key="recycle" tab="回收站">
        <a-alert
          type="warning"
          show-icon
          message="回收站位于 .library_recycle（点开头并带 .nomedia，Emby/Jellyfin 不会扫描）。恢复会把目录搬回原位、按快照补回记录并解除抑制；如果挂载盘恢复后文件已重新出现，可以点“一键匹配恢复”。"
        />
        <div class="form-row">
          <a-space wrap>
            <a-button :loading="loadingRecycle" @click="loadRecycle">刷新回收站</a-button>
            <a-button type="primary" :loading="autoMatching" @click="autoMatchRestore">一键匹配恢复</a-button>
            <a-checkbox v-model:checked="recycleIncludeRestored" @change="loadRecycle">显示已恢复</a-checkbox>
            <a-select v-model:value="recycleBatch" style="width: 260px" allow-clear placeholder="按批次筛选" @change="loadRecycle">
              <a-select-option v-for="b in recycle?.batches || []" :key="b.batchId" :value="b.batchId">
                {{ formatTime(b.createdAt) }} · {{ reasonText[b.reason] || b.reason }} · {{ b.count }} 条（已恢复 {{ b.restoredCount }}）
              </a-select-option>
            </a-select>
          </a-space>
        </div>
        <div class="form-row" v-if="recycle?.items?.length">
          <a-popconfirm title="确认恢复当前列表里所有可恢复的条目？" ok-text="恢复" cancel-text="取消" @confirm="restoreAllInList">
            <a-button>恢复当前列表全部（{{ restorableItems.length }}）</a-button>
          </a-popconfirm>
        </div>
        <a-table
          class="library-table"
          :columns="recycleColumns"
          :data-source="recycle?.items || []"
          :loading="loadingRecycle"
          :pagination="{ pageSize: 10 }"
          row-key="id"
          size="small"
        >
          <template #bodyCell="{ column, record }">
            <template v-if="column.key === 'reason'">{{ reasonText[record.reason] || record.reason }}</template>
            <template v-else-if="column.key === 'createdAt'">{{ formatTime(record.createdAt) }}</template>
            <template v-else-if="column.key === 'status'">
              <a-tag :color="record.restored ? 'default' : record.restorable ? 'green' : 'orange'">{{ record.statusText }}</a-tag>
            </template>
            <template v-else-if="column.key === 'action'">
              <a-button v-if="!record.restored" size="small" :disabled="!record.restorable" @click="restoreOne(record)">恢复</a-button>
            </template>
          </template>
        </a-table>
      </a-tab-pane>

      <!-- 视频体检 -->
      <a-tab-pane key="health" tab="视频体检">
        <div class="section-card">
          <div class="section-head">
            <b>视频体检</b>
            <span class="form-tip">只读检查文件、目录、命名、重复、存储根、回收站、数据库与 ffmpeg；不改动任何文件与记录，每项异常带修复入口。</span>
          </div>
          <div class="toolbar">
            <a-button type="primary" :loading="isTaskRunning('health_check')" @click="startHealthCheck">开始体检</a-button>
            <span v-if="healthReport" class="form-tip">
              上次体检：{{ formatTime(healthReport.checkedAt) }} · 记录 {{ healthReport.videoCount }} · 作者 {{ healthReport.authorCount }} ·
              占用 {{ formatSize(healthReport.totalSize) }} · 数据库 {{ formatSize(healthReport.databaseBytes) }}（磁盘余量 {{ formatSize(healthReport.databaseFreeBytes) }}）
            </span>
          </div>
          <div v-if="healthReport" class="health-summary">
            <a-tag :color="healthReport.dangerCount ? 'red' : 'green'">需处理 {{ healthReport.dangerCount }} 项</a-tag>
            <a-tag :color="healthReport.warningCount ? 'orange' : 'green'">待关注 {{ healthReport.warningCount }} 项</a-tag>
            <a-tag :color="healthReport.ffmpegAvailable ? 'green' : 'default'">ffmpeg {{ healthReport.ffmpegAvailable ? '可用' : '不可用' }}</a-tag>
          </div>
          <a-table
            v-if="healthReport"
            class="library-table"
            :columns="healthColumns"
            :data-source="healthReport.items || []"
            row-key="key"
            size="small"
            :pagination="{ pageSize: 20 }"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'severity'">
                <a-tag :color="healthColor(record.severity)">{{ healthText[record.severity] || record.severity }}</a-tag>
              </template>
              <template v-else-if="column.key === 'count'">{{ record.count }}</template>
              <template v-else-if="column.key === 'samples'">
                <div v-for="(s, i) in (record.samples || []).slice(0, 3)" :key="i" class="health-sample">{{ s }}</div>
              </template>
              <template v-else-if="column.key === 'fix'">
                <a-button v-if="record.fixTab" size="small" type="link" @click="handleHealthFix(record.fixTab)">去修复</a-button>
                <span v-else class="form-tip">—</span>
              </template>
            </template>
          </a-table>
          <a-empty v-if="!healthReport && !isTaskRunning('health_check')" description="还没有体检报告，点击“开始体检”生成" />
        </div>
      </a-tab-pane>

      <!-- 后台任务 -->
      <a-tab-pane key="tasks" tab="后台任务">
        <div class="section-card">
          <div class="section-head">
            <b>后台任务</b>
            <span class="form-tip">历史迁移、重复扫描、缺失清理、批量删除、视频体检都在后台运行，进度实时写入；任务中可暂停/继续/停止。</span>
          </div>
          <div class="toolbar">
            <a-button :loading="loadingTasks" @click="loadTasks(true)">刷新任务列表</a-button>
          </div>
          <a-table
            class="library-table"
            :columns="taskColumns"
            :data-source="taskList"
            row-key="id"
            size="small"
            :pagination="{ pageSize: 10 }"
          >
            <template #bodyCell="{ column, record }">
              <template v-if="column.key === 'type'">{{ taskTypeText[record.type] || record.type }}</template>
              <template v-else-if="column.key === 'status'">
                <a-tag :color="taskStatusColor(record.status, record.paused)">{{ taskStatusText(record) }}</a-tag>
              </template>
              <template v-else-if="column.key === 'progress'">
                <span v-if="record.total > 0">{{ record.done }} / {{ record.total }}</span>
                <span v-else class="form-tip">—</span>
              </template>
              <template v-else-if="column.key === 'createdAt'">{{ formatTime(record.createdAt) }}</template>
              <template v-else-if="column.key === 'finishedAt'">{{ formatTime(record.finishedAt) }}</template>
              <template v-else-if="column.key === 'action'">
                <a-space v-if="record.status === 'running'" size="small">
                  <a-button v-if="!record.paused" size="small" @click="taskAction(record, 'pause')">暂停</a-button>
                  <a-button v-else size="small" @click="taskAction(record, 'resume')">继续</a-button>
                  <a-button size="small" danger @click="taskAction(record, 'stop')">停止</a-button>
                </a-space>
                <a-button v-if="record.resultJson" size="small" type="link" @click="viewTaskResult(record)">查看结果</a-button>
                <span v-if="record.status !== 'running' && !record.resultJson" class="form-tip">—</span>
              </template>
            </template>
          </a-table>
        </div>
      </a-tab-pane>
    </a-tabs>

    <FeedPlayer
      v-if="playerVisible"
      :items="playerItems"
      :start-index="playerStart"
      :total="videoPage.total || playerItems.length"
      :has-more="playerItems.length < (videoPage.total || 0)"
      @close="closePlayer"
      @load-more="loadPlayerMore"
      @author="onPlayerAuthor"
    />

    <a-modal
      v-model:visible="guideVisible"
      title="视频管理首次使用引导"
      :width="640"
      :footer="null"
      :mask-closable="false"
    >
      <div class="guide-body">
        <p>检测到首次使用新版视频管理，按下面几步熟悉一下即可，所有操作都不强制：</p>
        <ol class="guide-list">
          <li>
            <b>先看备份与等待机制：</b>整理、清理、改名等批量操作前会自动等待同步任务结束，并把 SQLite 数据库备份到 <code>db/backup/</code>（保留最近三份），每次整理都记录批次号，可按批次回滚。
          </li>
          <li>
            <b>先做一次视频体检：</b>只读检查文件缺失、0 字节、共用目录、纯数字目录、重复记录、作者改名、存储根、回收站与数据库完整性，每项异常都带修复入口。
          </li>
          <li>
            <b>应用推荐的文件夹模板：</b>推荐 <code>{date}-{author}-{title}</code>（发布时间-作者-标题），作品目录一眼看出时间与作者；文件名继续沿用系统命名规则。可在「系统配置 &gt; 命名规则」随时修改。
          </li>
          <li>
            <b>下载设置已迁移：</b>统一根、目录结构、优先级、回收站目录在「系统配置 &gt; 存储位置」；文件夹模板、备注名优先、作者改名策略在「系统配置 &gt; 命名规则」。抖音授权页的收藏/喜欢/关注目录在启用统一根后会置灰并提示，合集、短剧不受影响。
          </li>
        </ol>
        <div class="guide-actions">
          <a-space wrap>
            <a-button @click="guideOpenStorage">打开存储位置设置</a-button>
            <a-button :loading="guideApplying" @click="guideApplyTemplate">应用推荐文件夹模板</a-button>
            <a-button type="primary" @click="guideStartHealth">开始视频体检</a-button>
            <a-button @click="completeGuide">知道了</a-button>
          </a-space>
        </div>
      </div>
    </a-modal>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue';
import { message, Modal } from 'ant-design-vue';
import { useRoute, useRouter } from 'vue-router';
import http from '@/store/http';
import FeedPlayer from '@/pages/feed/FeedPlayer.vue';

const route = useRoute();
const router = useRouter();

const activeTab = ref('videos');
const loadingOverview = ref(false);
const overview = reactive<any>({});
const runningTasks = reactive<Record<string, any>>({});
const taskTimers: Record<string, any> = {};
const pollingIds = new Set<string>();
const taskList = ref<any[]>([]);
const loadingTasks = ref(false);

const runningTaskList = computed(() => Object.values(runningTasks).filter((t: any) => t && t.status === 'running'));
const isTaskRunning = (type: string) => Object.values(runningTasks).some((t: any) => t && t.status === 'running' && t.type === type);

const videoTypeText: Record<string, string> = {
  dy_collects: '收藏',
  dy_favorite: '喜欢',
  dy_follows: '关注',
  dy_mix: '合集',
  dy_series: '短剧',
  dy_custom_collect: '自定义收藏夹',
};
const layoutText: Record<string, string> = { author: '按作者', month: '按发布年月', flat: '全部平铺' };
const planStatusText: Record<string, string> = { ready: '可执行', unchanged: '无需调整', skip: '跳过' };
const levelText: Record<string, string> = { aweme_id: '同作品 ID', sha256: '同文件内容', perceptual: '画面相似' };
const reasonText: Record<string, string> = { duplicate: '重复清理', missing: '缺失清理', batch_delete: '批量删除' };
const taskTypeText: Record<string, string> = {
  migrate: '历史迁移',
  duplicate_scan: '重复扫描',
  clean_missing: '缺失清理',
  batch_delete: '批量删除',
  health_check: '视频体检',
};
const healthText: Record<string, string> = { ok: '正常', info: '提示', warn: '待关注', danger: '需处理' };

// ---------- 概览与设置摘要 ----------
const settings = reactive<any>({
  unifiedRootEnabled: false,
  unifiedRootPath: '/app/all',
  layout: 'author',
  savePathPriority: 'root',
  preferRemarkForNaming: false,
  folderNameTemplate: '{title}',
  systemFileNameTemplate: '',
  fileNameSeparator: '',
  recycleBasePath: '',
  recyclePath: '',
  playbackAutoNext: true,
  playbackMuted: true,
  playbackSpeed: 1,
  authorRenamePolicy: 'notify',
  guidePending: false,
});

const storageSummary = computed(() => {
  if (settings.unifiedRootEnabled) return `统一下载根 ${settings.unifiedRootPath || '/app/all'}`;
  return '按抖音授权页各自目录存放（未启用统一根）';
});

function buildSettingPayload(overrides: Record<string, any> = {}) {
  return {
    unifiedRootEnabled: settings.unifiedRootEnabled,
    unifiedRootPath: settings.unifiedRootPath || '/app/all',
    layout: settings.layout || 'author',
    savePathPriority: settings.savePathPriority || 'root',
    preferRemarkForNaming: settings.preferRemarkForNaming ?? false,
    folderNameTemplate: settings.folderNameTemplate || '{title}',
    recyclePath: settings.recyclePath || '',
    playbackAutoNext: settings.playbackAutoNext ?? true,
    playbackMuted: settings.playbackMuted ?? true,
    playbackSpeed: settings.playbackSpeed ?? 1,
    authorRenamePolicy: settings.authorRenamePolicy || 'notify',
    ...overrides,
  };
}

let planModeInitialized = false;
async function loadSettings() {
  try {
    const res: any = await http.request<string, any>('/api/library/settings', 'get');
    const data = res.data || {};
    Object.assign(settings, data);
    if (!planModeInitialized) {
      planForm.mode = data.layout || 'author';
      planModeInitialized = true;
    }
    if (data.guidePending) {
      guideVisible.value = true;
    }
  } catch (err: any) {
    message.error(err?.message || '加载设置摘要失败');
  }
}

function goSetting(tab: string, focus?: string) {
  router.push({ path: '/set', query: focus ? { tab, focus } : { tab } });
}

function formatSize(bytes?: number) {
  if (!bytes) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let value = bytes;
  let index = 0;
  while (value >= 1024 && index < units.length - 1) {
    value /= 1024;
    index++;
  }
  return value.toFixed(index === 0 ? 0 : 1) + ' ' + units[index];
}

function formatTime(value?: string) {
  if (!value) return '—';
  return String(value).replace('T', ' ').slice(0, 19);
}

function fileNameOf(path?: string) {
  if (!path) return '';
  const parts = String(path).split(/[\\/]/);
  return parts[parts.length - 1] || '';
}

async function loadOverview() {
  loadingOverview.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/overview', 'get');
    Object.assign(overview, res.data || {});
  } catch (err: any) {
    message.error(err?.message || '加载概览失败');
  } finally {
    loadingOverview.value = false;
  }
}

async function refreshAll() {
  await Promise.all([loadOverview(), loadSettings(), loadRenames(), loadRecycle(), loadTasks(false)]);
  await queryVideos(filters.pageIndex);
}

// ---------- 任务 ----------
function taskStatusText(task: any) {
  if (task.status === 'running') return task.paused ? '已暂停' : '运行中';
  if (task.status === 'done') return '已完成';
  if (task.status === 'stopped') return '已停止';
  if (task.status === 'failed') return '失败';
  return task.status || '—';
}

function taskStatusColor(status: string, paused = false) {
  if (status === 'running') return paused ? 'default' : 'processing';
  if (status === 'done') return 'green';
  if (status === 'stopped') return 'orange';
  if (status === 'failed') return 'red';
  return 'default';
}

function camelizeKeys(value: any): any {
  if (Array.isArray(value)) return value.map(camelizeKeys);
  if (value && typeof value === 'object') {
    const out: Record<string, any> = {};
    Object.keys(value).forEach((key) => {
      out[key.charAt(0).toLowerCase() + key.slice(1)] = camelizeKeys(value[key]);
    });
    return out;
  }
  return value;
}

function parseTaskResult(task: any) {
  if (!task?.resultJson) return null;
  try {
    // 任务结果统一按 camelCase 解析，兼容历史版本存下的 PascalCase 结果
    return camelizeKeys(JSON.parse(task.resultJson));
  } catch {
    return null;
  }
}

function pollTask(id: string, onDone?: (task: any) => void) {
  if (pollingIds.has(id)) return;
  pollingIds.add(id);
  const tick = async () => {
    try {
      const res: any = await http.request<string, any>('/api/library/tasks/' + id, 'get');
      const task = res.data;
      if (!task) {
        pollingIds.delete(id);
        delete runningTasks[id];
        return;
      }
      runningTasks[id] = task;
      if (task.status === 'running') {
        taskTimers[id] = setTimeout(tick, 1500);
        return;
      }
      pollingIds.delete(id);
      delete taskTimers[id];
      delete runningTasks[id];
      http.request('/api/library/tasks/' + id + '/ack', 'post_json', {}).catch(() => null);
      onDone?.(task);
      loadTasks(false);
    } catch {
      taskTimers[id] = setTimeout(tick, 4000);
    }
  };
  tick();
}

async function startTask(url: string, body: any, onDone?: (task: any) => void) {
  try {
    const res: any = await http.request<string, any>(url, 'post_json', body || {});
    if (res.code !== 0 || !res.data) {
      message.error(res.message || '任务启动失败');
      return null;
    }
    const task = res.data;
    runningTasks[task.id] = task;
    message.info((task.title || '任务') + ' 已在后台开始，可以继续其它操作');
    pollTask(task.id, onDone);
    loadTasks(false);
    return task;
  } catch (err: any) {
    message.error(err?.message || '任务启动失败');
    return null;
  }
}

async function loadTasks(showError = false) {
  loadingTasks.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/tasks?take=30', 'get');
    const list = Array.isArray(res.data) ? res.data : [];
    taskList.value = list;
    for (const task of list) {
      if (task.status === 'running' && !runningTasks[task.id]) {
        runningTasks[task.id] = task;
        pollTask(task.id);
      }
    }
  } catch (err: any) {
    if (showError) message.error(err?.message || '加载任务列表失败');
  } finally {
    loadingTasks.value = false;
  }
}

async function taskAction(task: any, action: 'pause' | 'resume' | 'stop') {
  try {
    const res: any = await http.request<string, any>('/api/library/tasks/' + task.id + '/' + action, 'post_json', {});
    if (res.code !== 0) {
      message.warning(res.message || '操作失败');
      return;
    }
    if (action === 'pause') {
      task.paused = true;
      task.message = '已暂停';
    } else if (action === 'resume') {
      task.paused = false;
      task.message = '继续运行';
    } else {
      task.message = '正在停止，等待当前条目处理完成';
    }
    message.success(action === 'pause' ? '已暂停，当前条目处理完后停住' : action === 'resume' ? '已继续' : '已发出停止请求');
  } catch (err: any) {
    message.error(err?.message || '操作失败');
  }
}

function viewTaskResult(task: any) {
  const data = parseTaskResult(task);
  if (!data) {
    message.info('该任务没有可展示的结果');
    return;
  }
  if (task.type === 'health_check') {
    healthReport.value = data;
    activeTab.value = 'health';
    return;
  }
  if (task.type === 'duplicate_scan') {
    applyDuplicateScan(data);
    activeTab.value = 'clean';
    return;
  }
  Modal.info({
    title: (task.title || '任务') + ' 结果',
    width: 680,
    content: JSON.stringify(data, null, 2).slice(0, 4000) || task.message,
    okText: '知道了',
  });
}

// ---------- 首次引导 ----------
const guideVisible = ref(false);
const guideApplying = ref(false);

async function completeGuide() {
  try {
    await http.request('/api/library/settings/guide-done', 'post_json', {});
    settings.guidePending = false;
  } catch {
    // 忽略，下次登录还会提示
  }
  guideVisible.value = false;
}

function guideOpenStorage() {
  completeGuide();
  goSetting('storage', 'unified-root');
}

async function guideApplyTemplate() {
  guideApplying.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/settings', 'post_json', buildSettingPayload({ folderNameTemplate: '{date}-{author}-{title}' }));
    if (res.code !== 0) {
      message.error(res.message || '保存推荐模板失败');
      return;
    }
    message.success('已应用推荐文件夹模板 {date}-{author}-{title}');
    await loadSettings();
    await completeGuide();
  } catch (err: any) {
    message.error(err?.message || '保存推荐模板失败');
  } finally {
    guideApplying.value = false;
  }
}

async function guideStartHealth() {
  await completeGuide();
  activeTab.value = 'health';
  startHealthCheck();
}

// ---------- 视频列表 ----------
const filters = reactive({
  keyword: '',
  type: '',
  dateFrom: '',
  dateTo: '',
  onlyMissing: false,
  sortBy: 'createTime',
  sortDesc: true,
  pageIndex: 1,
  pageSize: 20,
});
const querying = ref(false);
const videoPage = reactive<any>({ total: 0, items: [] });
const selection = ref<string[]>([]);
const viewMode = ref<'table' | 'wall'>('table');
const totalPages = computed(() => Math.max(1, Math.ceil((videoPage.total || 0) / filters.pageSize)));

const videoColumns = [
  { title: '标题', dataIndex: 'title', key: 'title', ellipsis: true, width: 260 },
  { title: '作者', key: 'author', width: 150, ellipsis: true },
  { title: '来源', key: 'type', width: 90 },
  { title: '分辨率', dataIndex: 'resolution', key: 'resolution', width: 100 },
  { title: '发布时间', key: 'createTime', width: 150 },
  { title: '大小', key: 'fileSize', width: 90 },
  { title: '状态', key: 'status', width: 78 },
  { title: '操作', key: 'action', width: 76 },
];

const videoPagination = computed(() => ({
  current: filters.pageIndex,
  pageSize: filters.pageSize,
  total: videoPage.total || 0,
  showSizeChanger: true,
  showTotal: (total: number) => `共 ${total} 条`,
}));

function coverUrl(id: string) {
  return '/api/video/cover/' + encodeURIComponent(id);
}

function hideImage(e: Event) {
  (e.target as HTMLElement).style.display = 'none';
}

async function fetchPage(pageIndex: number, pageSize: number) {
  const res: any = await http.request<string, any>('/api/library/videos/query', 'post_json', {
    keyword: filters.keyword,
    type: filters.type,
    dateFrom: filters.dateFrom || null,
    dateTo: filters.dateTo || null,
    onlyMissing: filters.onlyMissing,
    sortBy: filters.sortBy,
    sortDesc: filters.sortDesc,
    pageIndex,
    pageSize,
  });
  if (res.code !== 0) throw new Error(res.message || '查询失败');
  return res.data || { total: 0, items: [] };
}

async function queryVideos(pageIndex = filters.pageIndex) {
  filters.pageIndex = pageIndex;
  querying.value = true;
  try {
    const data = await fetchPage(filters.pageIndex, filters.pageSize);
    Object.assign(videoPage, data);
    selection.value = [];
  } catch (err: any) {
    message.error(err?.message || '查询失败');
  } finally {
    querying.value = false;
  }
}

function onVideoTableChange(pagination: any) {
  if (pagination.pageSize !== filters.pageSize) {
    filters.pageSize = pagination.pageSize;
    queryVideos(1);
  } else {
    queryVideos(pagination.current);
  }
}

function onSelectChange(keys: any[]) {
  selection.value = keys as string[];
}

function toggleSelect(id: string) {
  if (selection.value.includes(id)) {
    selection.value = selection.value.filter((x) => x !== id);
  } else {
    selection.value = [...selection.value, id];
  }
}

function selectCurrentPage() {
  const ids = (videoPage.items || []).map((x: any) => x.videoId);
  const merged = new Set([...selection.value, ...ids]);
  selection.value = Array.from(merged);
}

async function batchDelete() {
  const ids = [...selection.value];
  if (!ids.length) return;
  await startTask('/api/library/tasks/batch-delete', { videoIds: ids }, async (task) => {
    if (task.status === 'failed') {
      Modal.error({ title: '批量删除失败', content: task.message || '请查看 docker 日志' });
      return;
    }
    const data = parseTaskResult(task);
    if (data) {
      message.success(data.message || `批量删除完成：${data.cleaned || 0} 条（批次 ${data.batchId || ''}）`);
    } else if (task.status === 'stopped') {
      message.info(task.message || '任务已停止');
    }
    selection.value = [];
    await Promise.all([queryVideos(1), loadOverview()]);
  });
}

// ---------- 播放器 ----------
const playerVisible = ref(false);
const playerItems = ref<any[]>([]);
const playerStart = ref(0);
const playerPageIndex = ref(1);
const playerLoadingMore = ref(false);

function toFeedItem(video: any) {
  return {
    id: video.videoId,
    title: video.title,
    author: video.authorDisplay || video.author || '未知作者',
    authorId: video.authorId,
    type: video.type,
    typeName: video.typeName || videoTypeText[video.type] || video.type,
    createTime: video.createTime,
    resolution: video.resolution,
  };
}

function openPlayer(index: number) {
  const items = videoPage.items || [];
  if (!items.length) return;
  playerItems.value = items.map(toFeedItem);
  playerStart.value = Math.max(0, Math.min(index, items.length - 1));
  playerPageIndex.value = filters.pageIndex;
  playerVisible.value = true;
}

function openPlayerById(videoId: string) {
  const index = (videoPage.items || []).findIndex((x: any) => x.videoId === videoId);
  openPlayer(index < 0 ? 0 : index);
}

function closePlayer() {
  playerVisible.value = false;
}

async function loadPlayerMore() {
  if (playerLoadingMore.value) return;
  const total = videoPage.total || 0;
  if (playerItems.value.length >= total) return;
  const next = playerPageIndex.value + 1;
  playerLoadingMore.value = true;
  try {
    const data = await fetchPage(next, filters.pageSize);
    if (data.items?.length) {
      playerItems.value = [...playerItems.value, ...data.items.map(toFeedItem)];
      playerPageIndex.value = next;
    }
  } catch {
    // 加载下一批失败时不打断当前播放
  } finally {
    playerLoadingMore.value = false;
  }
}

function onPlayerAuthor(item: any) {
  playerVisible.value = false;
  activeTab.value = 'videos';
  filters.keyword = item?.author || '';
  queryVideos(1);
}

// ---------- 整理迁移 ----------
const loadingRenames = ref(false);
const renameRows = ref<any[]>([]);
const applyingAuthor = ref('');
const selectedAuthors = ref<string[]>([]);
const batchRenaming = ref(false);
const renameColumns = [
  { title: '作者 ID', dataIndex: 'authorId', key: 'authorId', width: 200 },
  { title: '当前名', dataIndex: 'currentName', key: 'currentName', width: 150 },
  { title: '曾用名', key: 'previousNames', width: 220 },
  { title: '作品数', dataIndex: 'videoCount', key: 'videoCount', width: 84 },
  { title: '最近同步', key: 'lastSyncTime', width: 160 },
  { title: '操作', key: 'action', width: 140 },
];

const organizeAuthorId = ref('');
const organizeAuthorName = ref('');
const planForm = reactive({ mode: 'author', useSystemFileNameTemplate: true, fileNameTemplate: '' });
const planning = ref(false);
const applying = ref(false);
const plan = ref<any>(null);
const lastBatchId = ref('');
const rollbackBatchId = ref('');
const rollingBack = ref(false);
const planColumns = [
  { title: '标题', dataIndex: 'title', key: 'title', ellipsis: true, width: 200 },
  { title: '作者', dataIndex: 'author', key: 'author', width: 110 },
  { title: '旧目录', dataIndex: 'oldFolder', key: 'oldFolder', ellipsis: true, width: 220 },
  { title: '新目录', dataIndex: 'newFolder', key: 'newFolder', ellipsis: true, width: 220 },
  { title: '新文件名', key: 'newName', ellipsis: true, width: 180 },
  { title: '状态', dataIndex: 'status', key: 'status', width: 86 },
  { title: '原因', dataIndex: 'reason', key: 'reason', ellipsis: true, width: 140 },
];

async function loadRenames() {
  loadingRenames.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/author-renames', 'get');
    renameRows.value = Array.isArray(res.data) ? res.data : [];
    selectedAuthors.value = selectedAuthors.value.filter((id) => renameRows.value.some((r) => r.authorId === id));
  } catch (err: any) {
    message.error(err?.message || '加载改名列表失败');
  } finally {
    loadingRenames.value = false;
  }
}

function onAuthorSelectChange(keys: any[]) {
  selectedAuthors.value = keys as string[];
}

function planPayload() {
  return {
    mode: planForm.mode,
    useSystemFileNameTemplate: planForm.useSystemFileNameTemplate,
    fileNameTemplate: planForm.useSystemFileNameTemplate ? '' : planForm.fileNameTemplate,
    authorId: organizeAuthorId.value || undefined,
  };
}

async function loadPlan() {
  planning.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/plan', 'post_json', planPayload());
    if (res.code !== 0) {
      message.error(res.message || '生成预览失败');
      return;
    }
    plan.value = res.data || null;
  } catch (err: any) {
    message.error(err?.message || '生成预览失败');
  } finally {
    planning.value = false;
  }
}

async function applyPlan() {
  applying.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/apply', 'post_json', planPayload());
    if (res.code !== 0) {
      message.error(res.message || '执行失败');
      return;
    }
    const data = res.data || {};
    lastBatchId.value = data.batchId || '';
    rollbackBatchId.value = data.batchId || '';
    message.success(`执行完成：成功 ${data.succeeded || 0}，失败 ${data.failed || 0}`);
    if (data.failed > 0) {
      Modal.warning({
        title: '部分条目执行失败',
        content: (data.items || [])
          .filter((x: any) => !x.success)
          .slice(0, 10)
          .map((x: any) => `${x.title || x.videoId}：${x.message}`)
          .join('；'),
      });
    }
    await Promise.all([loadPlan(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '执行失败');
  } finally {
    applying.value = false;
  }
}

async function rollback() {
  rollingBack.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/rollback', 'post_json', { batchId: rollbackBatchId.value });
    if (res.code !== 0) {
      message.error(res.message || '回滚失败');
      return;
    }
    const data = res.data || {};
    message.success(`回滚完成：成功 ${data.succeeded || 0}，失败 ${data.failed || 0}`);
    await Promise.all([loadPlan(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '回滚失败');
  } finally {
    rollingBack.value = false;
  }
}

function startMigrate() {
  startTask('/api/library/tasks/migrate', {}, async (task) => {
    if (task.status === 'failed') {
      Modal.error({ title: '历史迁移失败', content: task.message || '请查看 docker 日志' });
      return;
    }
    const data = parseTaskResult(task);
    if (data) {
      message.success(`历史迁移完成：成功 ${data.succeeded || 0}，失败 ${data.failed || 0}（批次 ${data.batchId || ''}）`);
    } else if (task.status === 'stopped') {
      message.info(task.message || '迁移已停止');
    }
    await Promise.all([loadOverview(), loadPlan()]);
  });
}

function applySingleAuthor(record: any) {
  return http.request<string, any>('/api/library/author-renames/apply', 'post_json', {
    authorId: record.authorId,
    newName: record.currentName,
  });
}

async function applyAuthorRename(record: any) {
  applyingAuthor.value = record.authorId;
  try {
    const res = await applySingleAuthor(record);
    if ((res as any).code !== 0) {
      message.error((res as any).message || '应用改名失败');
      return;
    }
    const data = (res as any).data || {};
    message.success(`已更新 ${data.updatedVideos || 0} 条记录，迁移 ${data.movedFolders || 0} 个目录`);
    await Promise.all([loadRenames(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '应用改名失败');
  } finally {
    applyingAuthor.value = '';
  }
}

async function applyAuthors(rows: any[]) {
  if (!rows.length) return;
  batchRenaming.value = true;
  let updatedVideos = 0;
  let movedFolders = 0;
  let failed = 0;
  try {
    for (const row of rows) {
      try {
        const res: any = await applySingleAuthor(row);
        if (res.code !== 0) {
          failed++;
          continue;
        }
        updatedVideos += res.data?.updatedVideos || 0;
        movedFolders += res.data?.movedFolders || 0;
      } catch {
        failed++;
      }
    }
    message.success(`作者改名完成：${rows.length - failed}/${rows.length} 位，更新 ${updatedVideos} 条记录，迁移 ${movedFolders} 个目录${failed ? `，失败 ${failed} 位` : ''}`);
    selectedAuthors.value = [];
    await Promise.all([loadRenames(), loadOverview()]);
  } finally {
    batchRenaming.value = false;
  }
}

function applySelectedAuthors() {
  const rows = renameRows.value.filter((r) => selectedAuthors.value.includes(r.authorId));
  if (!rows.length) return;
  Modal.confirm({
    title: `确认统一选中的 ${rows.length} 位作者？`,
    content: '将把作品记录与关注列表里的作者名统一为当前名，并把作者目录改成新名（不改作品文件夹名）；执行前会自动等待同步任务结束并备份数据库。',
    okText: '确认统一',
    cancelText: '取消',
    onOk: () => applyAuthors(rows),
  });
}

function applyAllAuthors() {
  const rows = [...renameRows.value];
  if (!rows.length) return;
  Modal.confirm({
    title: `确认一键统一全部 ${rows.length} 位作者？`,
    content: '将逐位回写作品记录与关注列表，并把作者目录改成新名；执行前会自动等待同步任务结束并备份数据库。',
    okText: '全部统一',
    cancelText: '取消',
    onOk: () => applyAuthors(rows),
  });
}

function clearOrganizeAuthor() {
  organizeAuthorId.value = '';
  organizeAuthorName.value = '';
  plan.value = null;
  router.replace({ path: '/library', query: { tab: 'organize' } });
}

// ---------- 重复清理与缺失清理 ----------
const cleaning = ref(false);
const scanDeep = ref(false);
const duplicateScan = ref<any>(null);
const duplicateGroups = ref<any[]>([]);
const keepSelections = reactive<Record<string, string>>({});

function applyDuplicateScan(data: any) {
  duplicateScan.value = data;
  duplicateGroups.value = data.groups || [];
  Object.keys(keepSelections).forEach((key) => delete keepSelections[key]);
  for (const group of duplicateGroups.value) {
    keepSelections[group.key] = group.recommendKeepVideoId || group.items?.[0]?.videoId || '';
  }
}

function scanDuplicates() {
  startTask('/api/library/tasks/scan-duplicates', { includePerceptual: scanDeep.value }, (task) => {
    if (task.status === 'failed') {
      Modal.error({ title: '重复扫描失败', content: task.message || '请查看 docker 日志' });
      return;
    }
    const data = parseTaskResult(task);
    if (!data) {
      if (task.status === 'stopped') message.info(task.message || '扫描已停止');
      return;
    }
    if (task.status === 'stopped' && !data.warning) {
      data.warning = '任务已停止，以下为已扫出的部分结果';
    }
    applyDuplicateScan(data);
    if (task.status === 'stopped') {
      message.info(`扫描已停止，保留已扫出的 ${data.groupCount || 0} 组重复`);
    } else {
      message.success(`扫描完成：${data.groupCount || 0} 组重复，可释放约 ${formatSize(data.reclaimableBytes)}`);
    }
  });
}

function confirmCleanAll() {
  const groups = duplicateGroups.value
    .map((group) => ({
      keepVideoId: keepSelections[group.key],
      removeVideoIds: (group.items || []).map((x: any) => x.videoId).filter((id: string) => id !== keepSelections[group.key]),
    }))
    .filter((group) => group.keepVideoId && group.removeVideoIds.length > 0);

  if (!groups.length) {
    message.info('没有可清理的组');
    return;
  }

  const total = groups.reduce((sum, group) => sum + group.removeVideoIds.length, 0);
  Modal.confirm({
    title: '确认清理重复项',
    content: `将把 ${total} 条非保留作品的目录移入回收站（.library_recycle，可恢复），删除对应记录并登记抑制；执行前会自动等待同步任务结束并备份数据库。确认继续？`,
    okText: '确认清理',
    okType: 'danger',
    cancelText: '取消',
    onOk: async () => {
      cleaning.value = true;
      try {
        const res: any = await http.request<string, any>('/api/library/duplicates/clean', 'post_json', { groups });
        if (res.code !== 0) {
          message.error(res.message || '清理失败');
          return;
        }
        const data = res.data || {};
        message.success(`清理完成：成功 ${data.cleaned || 0}，跳过 ${data.skipped || 0}，失败 ${data.failed || 0}`);
        await Promise.all([loadOverview(), loadRecycle()]);
        scanDuplicates();
      } catch (err: any) {
        message.error(err?.message || '清理失败');
      } finally {
        cleaning.value = false;
      }
    },
  });
}

const scanningMissing = ref(false);
const missingScan = ref<any>(null);
const missingScanIncludeRestored = ref(false);
const missingColumns = [
  { title: '标题', dataIndex: 'title', key: 'title', ellipsis: true, width: 220 },
  { title: '作者', dataIndex: 'author', key: 'author', width: 120 },
  { title: '来源', dataIndex: 'type', key: 'type', width: 100 },
  { title: '发布', key: 'createTime', width: 150 },
  { title: '大小', key: 'fileSize', width: 88 },
  { title: '原目录', key: 'folder', ellipsis: true },
];

async function scanMissing() {
  scanningMissing.value = true;
  try {
    const unix = Date.now();
    const res: any = await http.request<string, any>('/api/library/missing/scan?t=' + unix, 'get');
    missingScan.value = res.data || null;
  } catch (err: any) {
    message.error(err?.message || '扫描缺失记录失败');
  } finally {
    scanningMissing.value = false;
  }
}

function confirmCleanMissing() {
  const scan = missingScan.value;
  if (!scan || !scan.missingCount) return;
  const doClean = (confirmed: boolean) => {
    Modal.confirm({
      title: '确认清理缺失记录',
      content: `将删除 ${scan.missingCount} 条缺失记录并登记抑制（不移动文件），之后可在回收站恢复；删除前会备份数据库。`,
      okText: '确认清理',
      okType: 'danger',
      cancelText: '取消',
      onOk: () => {
        startTask('/api/library/tasks/clean-missing', { all: true, confirmed }, async (task) => {
          if (task.status === 'failed') {
            Modal.error({ title: '缺失清理失败', content: task.message || '请查看 docker 日志' });
            return;
          }
          const data = parseTaskResult(task);
          if (data) {
            message.success(data.message || `清理完成：${data.cleaned || 0} 条（批次 ${data.batchId || ''}）`);
          } else if (task.status === 'stopped') {
            message.info(task.message || '任务已停止');
          }
          await Promise.all([scanMissing(), loadOverview(), loadRecycle()]);
        });
      },
    });
  };
  if ((scan.ratio || 0) > 0.3) {
    Modal.confirm({
      title: '缺失比例超过三成，请先核对',
      content: `当前缺失 ${scan.missingCount} / ${scan.totalVideos} 条（约 ${Math.round((scan.ratio || 0) * 100)}%）。这通常是挂载盘未挂上、或搬家后文件路径没对上造成的。请确认磁盘挂载正常、文件确实丢失后再继续。`,
      okText: '我已核对，继续',
      okType: 'danger',
      cancelText: '取消',
      onOk: () => doClean(true),
    });
  } else {
    doClean(false);
  }
}

// ---------- 回收站 ----------
const recycle = ref<any>(null);
const recycleBatch = ref<string | undefined>(undefined);
const recycleIncludeRestored = ref(false);
const loadingRecycle = ref(false);
const autoMatching = ref(false);
const recycleColumns = [
  { title: '标题', dataIndex: 'title', key: 'title', ellipsis: true, width: 200 },
  { title: '作者', dataIndex: 'author', key: 'author', width: 110 },
  { title: '原因', key: 'reason', width: 100 },
  { title: '原目录', dataIndex: 'oldFolder', key: 'oldFolder', ellipsis: true },
  { title: '清理时间', key: 'createdAt', width: 150 },
  { title: '状态', key: 'status', width: 100 },
  { title: '操作', key: 'action', width: 80 },
];
const restorableItems = computed(() => (recycle.value?.items || []).filter((x: any) => x.restorable && !x.restored));

async function loadRecycle() {
  loadingRecycle.value = true;
  try {
    const query = `includeRestored=${recycleIncludeRestored.value}` + (recycleBatch.value ? `&batchId=${encodeURIComponent(recycleBatch.value)}` : '');
    const res: any = await http.request<string, any>('/api/library/recycle?' + query, 'get');
    recycle.value = res.data || null;
  } catch (err: any) {
    message.error(err?.message || '加载回收站失败');
  } finally {
    loadingRecycle.value = false;
  }
}

async function restoreOne(record: any) {
  try {
    const res: any = await http.request<string, any>('/api/library/recycle/restore', 'post_json', { ids: [record.id] });
    const data = res.data || {};
    if (data.restored > 0) {
      message.success('已恢复');
    } else {
      message.warning((data.items || [])[0]?.message || '该条目无法恢复');
    }
    await Promise.all([loadRecycle(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '恢复失败');
  }
}

async function restoreAllInList() {
  const ids = restorableItems.value.map((x: any) => x.id);
  if (!ids.length) return;
  try {
    const res: any = await http.request<string, any>('/api/library/recycle/restore', 'post_json', { ids });
    const data = res.data || {};
    message.success(`恢复完成：成功 ${data.restored || 0}，跳过 ${data.skipped || 0}，失败 ${data.failed || 0}`);
    await Promise.all([loadRecycle(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '恢复失败');
  }
}

async function autoMatchRestore() {
  autoMatching.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/recycle/auto-match', 'post_json', {});
    const data = res.data || {};
    message.success(`一键匹配恢复：恢复 ${data.restored || 0}，未匹配 ${data.skipped || 0}，失败 ${data.failed || 0}`);
    await Promise.all([loadRecycle(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '一键匹配恢复失败');
  } finally {
    autoMatching.value = false;
  }
}

// ---------- 视频体检 ----------
const healthReport = ref<any>(null);
const healthColumns = [
  { title: '级别', key: 'severity', width: 86 },
  { title: '检查项', dataIndex: 'title', key: 'title', width: 200 },
  { title: '数量', key: 'count', width: 70 },
  { title: '说明', dataIndex: 'message', key: 'message', ellipsis: true },
  { title: '样例', key: 'samples', width: 220 },
  { title: '操作', key: 'fix', width: 88 },
];

function healthColor(severity: string) {
  if (severity === 'danger') return 'red';
  if (severity === 'warn') return 'orange';
  if (severity === 'info') return 'blue';
  return 'green';
}

function startHealthCheck() {
  startTask('/api/library/tasks/health-check', {}, (task) => {
    if (task.status === 'failed') {
      Modal.error({ title: '视频体检失败', content: task.message || '请查看 docker 日志' });
      return;
    }
    const data = parseTaskResult(task);
    if (!data) {
      if (task.status === 'stopped') message.info(task.message || '体检已停止');
      return;
    }
    healthReport.value = data;
    activeTab.value = 'health';
    if (task.status === 'stopped') {
      message.info('体检已停止，展示已检查部分');
    } else {
      message.success(`体检完成：需处理 ${data.dangerCount || 0} 项，待关注 ${data.warningCount || 0} 项`);
    }
  });
}

function handleHealthFix(fixTab: string) {
  if (fixTab === 'videos-missing') {
    activeTab.value = 'videos';
    filters.onlyMissing = true;
    filters.sortBy = 'createTime';
    queryVideos(1);
    return;
  }
  if (fixTab === 'organize-author' || fixTab === 'organize-folder') {
    activeTab.value = 'organize';
    return;
  }
  if (fixTab === 'clean-duplicates' || fixTab === 'clean-missing') {
    activeTab.value = 'clean';
    if (fixTab === 'clean-missing') scanMissing();
    return;
  }
  if (fixTab === 'recycle') {
    activeTab.value = 'recycle';
    loadRecycle();
    return;
  }
  if (fixTab === 'settings') {
    goSetting('storage', 'unified-root');
    return;
  }
  if (fixTab === 'tasks') {
    activeTab.value = 'tasks';
    loadTasks(false);
  }
}

// ---------- 页签与路由 ----------
const taskColumns = [
  { title: '任务', dataIndex: 'title', key: 'title', width: 160, ellipsis: true },
  { title: '类型', key: 'type', width: 100 },
  { title: '状态', key: 'status', width: 96 },
  { title: '进度', key: 'progress', width: 100 },
  { title: '消息', dataIndex: 'message', key: 'message', ellipsis: true },
  { title: '创建', key: 'createdAt', width: 150 },
  { title: '结束', key: 'finishedAt', width: 150 },
  { title: '操作', key: 'action', width: 210 },
];

function onTabChange(key: any) {
  if (key === 'recycle') loadRecycle();
  if (key === 'tasks') loadTasks(false);
  if (key === 'organize') loadRenames();
}

const tabAlias: Record<string, string> = {
  videos: 'videos',
  batch: 'videos',
  organize: 'organize',
  authors: 'organize',
  structure: 'organize',
  clean: 'clean',
  duplicates: 'clean',
  missing: 'clean',
  recycle: 'recycle',
  health: 'health',
  tasks: 'tasks',
};

function applyRouteQuery() {
  const rawTab = String(route.query.tab || '');
  if (rawTab === 'settings') {
    router.replace({ path: '/set', query: { tab: 'storage' } });
    return;
  }
  activeTab.value = tabAlias[rawTab] || 'videos';
  if (route.query.authorId) {
    organizeAuthorId.value = String(route.query.authorId);
    organizeAuthorName.value = String(route.query.authorName || '');
    activeTab.value = 'organize';
  }
  if (route.query.onlyMissing === '1' || route.query.onlyMissing === 'true') {
    filters.onlyMissing = true;
  }
  queryVideos(1);
  if (activeTab.value === 'organize') loadRenames();
  if (activeTab.value === 'tasks') loadTasks(false);
}

watch(
  () => [route.query.tab, route.query.authorId, route.query.onlyMissing],
  () => applyRouteQuery()
);

onMounted(async () => {
  await loadSettings();
  loadOverview();
  loadRenames();
  loadRecycle();
  loadTasks(false);
  applyRouteQuery();
});
</script>

<style scoped>
.library-page {
  padding: 4px 0 24px;
}
.library-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  margin-bottom: 14px;
}
.library-head h2 {
  margin: 0 0 6px;
  font-size: 22px;
  font-weight: 600;
}
.library-head p {
  margin: 0;
  color: #667284;
  font-size: 13px;
}
.stat-row {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  gap: 12px;
  margin-bottom: 12px;
}
.stat-card {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 12px 14px;
  border: 1px solid #e8edf3;
  border-radius: 10px;
  background: #fff;
}
.stat-card span {
  color: #7b8798;
  font-size: 12px;
}
.stat-card b {
  font-size: 20px;
  font-weight: 600;
  color: #1d2939;
}
.stat-card.warn b {
  color: #d46b08;
}
.rule-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 18px;
  margin-bottom: 12px;
  padding: 10px 14px;
  border: 1px solid #e8edf3;
  border-radius: 10px;
  background: #f8fafc;
}
.rule-item {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 12px;
}
.rule-item span {
  color: #7b8798;
}
.rule-item b {
  color: #1d2939;
  font-weight: 600;
  max-width: 260px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.rule-links {
  margin-left: auto;
  display: flex;
  gap: 2px;
}
.task-bar {
  margin-bottom: 10px;
  padding: 8px 12px;
  border: 1px solid #e6f0ff;
  border-radius: 8px;
  background: #f5f9ff;
}
.task-line {
  display: flex;
  align-items: center;
  gap: 10px;
  font-size: 12px;
  color: #48566a;
  line-height: 28px;
}
.task-title {
  font-weight: 600;
}
.task-progress {
  color: #1677ff;
}
.task-msg {
  flex: 1;
  min-width: 120px;
  color: #8a95a5;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.task-actions {
  display: flex;
  gap: 6px;
}
.toolbar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 8px;
}
.toolbar-tip {
  margin-bottom: 8px;
  color: #8a95a5;
  font-size: 12px;
}
.form-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
  margin: 10px 0;
}
.form-label {
  color: #5a6677;
  font-size: 13px;
  min-width: 84px;
}
.form-tip {
  color: #8a95a5;
  font-size: 12px;
}
.section-card {
  margin-top: 12px;
  padding: 12px 14px;
  border: 1px solid #e8edf3;
  border-radius: 10px;
  background: #fff;
}
.section-head {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 10px;
  margin-bottom: 8px;
}
.section-head b {
  font-size: 15px;
  color: #1d2939;
}
.plan-summary {
  margin: 8px 0;
  color: #48566a;
  font-size: 13px;
}
.batch-tip {
  margin-left: 12px;
  color: #8a95a5;
}
.root-states {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin: 8px 0;
}
.library-table {
  margin-top: 8px;
}
.play-link {
  color: #1677ff;
  cursor: pointer;
}
.video-wall {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
  gap: 12px;
  margin-top: 10px;
}
.wall-card {
  border: 1px solid #e8edf3;
  border-radius: 10px;
  overflow: hidden;
  background: #fff;
  transition: box-shadow 0.15s, border-color 0.15s;
}
.wall-card:hover {
  border-color: #b7d3ff;
  box-shadow: 0 4px 14px rgba(22, 119, 255, 0.12);
}
.wall-card.selected {
  border-color: #1677ff;
  box-shadow: 0 0 0 2px rgba(22, 119, 255, 0.18);
}
.wall-cover {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  height: 150px;
  background: #f2f5f9;
  cursor: pointer;
  overflow: hidden;
}
.wall-cover img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}
.wall-play {
  position: absolute;
  padding: 4px 12px;
  border-radius: 999px;
  background: rgba(0, 0, 0, 0.55);
  color: #fff;
  font-size: 12px;
  opacity: 0;
  transition: opacity 0.15s;
}
.wall-cover:hover .wall-play {
  opacity: 1;
}
.wall-check {
  position: absolute;
  top: 6px;
  left: 8px;
  padding: 2px 4px;
  border-radius: 4px;
  background: rgba(255, 255, 255, 0.85);
}
.wall-info {
  padding: 8px 10px 10px;
}
.wall-title {
  color: #1d2939;
  font-size: 13px;
  font-weight: 600;
  line-height: 1.45;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.wall-meta {
  margin-top: 4px;
  color: #7b8798;
  font-size: 12px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.pager {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
  color: #5a6677;
  font-size: 13px;
}
.dup-group {
  margin-top: 12px;
  border: 1px solid #e8edf3;
  border-radius: 10px;
  background: #fff;
  overflow: hidden;
}
.dup-head {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
  background: #f7f9fc;
  border-bottom: 1px solid #eef2f7;
}
.dup-reason {
  color: #48566a;
  font-size: 13px;
}
.dup-items {
  display: flex;
  flex-direction: column;
}
.dup-item {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 8px 12px;
  border-bottom: 1px solid #f2f5f9;
  font-size: 13px;
  cursor: pointer;
}
.dup-item:last-child {
  border-bottom: none;
}
.dup-title {
  min-width: 180px;
  max-width: 260px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: #1d2939;
}
.dup-meta {
  min-width: 220px;
  color: #667284;
  font-size: 12px;
}
.dup-detail {
  color: #1677ff;
  font-size: 12px;
}
.dup-path {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: #8a95a5;
  font-size: 12px;
}
.dup-missing {
  color: #cf1322;
  font-size: 12px;
}
.dup-keep {
  color: #1677ff;
  font-size: 12px;
  font-weight: 600;
}
.health-summary {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-bottom: 6px;
}
.health-sample {
  color: #5a6677;
  font-size: 12px;
  line-height: 1.5;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.guide-body {
  color: #344054;
  font-size: 13px;
  line-height: 1.7;
}
.guide-list {
  margin: 8px 0 14px;
  padding-left: 20px;
}
.guide-list li {
  margin-bottom: 8px;
}
.guide-list code {
  padding: 1px 5px;
  border-radius: 4px;
  background: #f2f5f9;
  font-size: 12px;
}
.guide-actions {
  display: flex;
  justify-content: flex-end;
}
@media (max-width: 900px) {
  .stat-row {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .library-head {
    flex-direction: column;
    align-items: flex-start;
  }
}
</style>
