<template>
  <div class="task-center-page">
    <a-card :bordered="false" class="task-hero">
      <div class="task-hero__content">
        <div>
          <h2>任务中心</h2>
          <p>查看同步、重新替换、恢复、迁移和存储维护的真实结果。进度按条目阶段和数量展示。</p>
        </div>
        <div class="task-actions">
          <a-button :loading="startingSync" @click="startSync"><SyncOutlined />立即同步</a-button>
          <a-button
            class="storage-probe-action"
            :type="summary.storageHealth?.status === 1 ? 'primary' : 'default'"
            :danger="summary.storageHealth?.status === 1"
            :loading="probingStorage"
            @click="probeStorage"
          >
            <CloudSyncOutlined />
            {{ summary.storageHealth?.status === 1 ? '重新检测存储' : '检测存储' }}
          </a-button>
          <a-button @click="directoryRepairModal?.open()"><ToolOutlined />修复异常目录</a-button>
          <a-button class="failed-record-action" danger @click="failedRemovalModal?.open()"><DeleteOutlined />处理迁移失败记录</a-button>
          <a-button :loading="loading" @click="refreshAll"><ReloadOutlined />刷新</a-button>
        </div>
      </div>
      <a-alert
        v-if="summary.storageHealth?.status === 1"
        type="error"
        show-icon
        class="storage-alert"
        message="媒体存储已暂停"
        :description="summary.storageHealth.lastError || '连续三次存储失败，新的下载任务已停止写入。'"
      />
      <a-alert
        v-for="source in blockedSources"
        :key="source.cookieId"
        :type="source.requiresAuthorization ? 'error' : 'warning'"
        show-icon
        class="storage-alert"
        :message="source.requiresAuthorization ? `${source.cookieName || '抖音账号'}需要重新授权` : `${source.cookieName || '抖音账号'}的媒体来源正在冷却`"
        :description="sourceDescription(source)"
      >
        <template #action>
          <router-link to="/cok"><a-button size="small" :danger="source.requiresAuthorization">前往授权</a-button></router-link>
        </template>
      </a-alert>
    </a-card>

    <section class="summary-grid" aria-label="任务摘要">
      <a-card size="small"><a-statistic title="排队" :value="summary.queued" /></a-card>
      <a-card size="small"><a-statistic title="运行中" :value="summary.running" /></a-card>
      <a-card size="small"><a-statistic title="等待存储" :value="summary.waitingForStorage" /></a-card>
      <a-card size="small"><a-statistic title="等待来源" :value="summary.waitingForSource" /></a-card>
      <a-card size="small"><a-statistic title="失败/部分失败" :value="summary.failed" /></a-card>
      <a-card size="small"><a-statistic title="已完成" :value="summary.completed" /></a-card>
      <a-card size="small" class="storage-health-card">
        <div class="storage-health-card__title">存储状态</div>
        <a-tag :color="summary.storageHealth?.status === 1 ? 'error' : 'success'">
          {{ summary.storageHealth?.status === 1 ? '不可用' : '正常' }}
        </a-tag>
        <span v-if="summary.storageHealth?.consecutiveFailures" class="storage-health-card__failures">
          连续失败 {{ summary.storageHealth.consecutiveFailures }} 次
        </span>
      </a-card>
    </section>

    <a-card :bordered="false" class="task-list-card">
      <button v-if="viewportWidth <= 768" type="button" class="mobile-task-filter-trigger" @click="mobileFiltersOpen = !mobileFiltersOpen">
        <FilterOutlined />{{ mobileFiltersOpen ? '收起筛选' : '筛选任务' }}
      </button>
      <div v-show="viewportWidth > 768 || mobileFiltersOpen" class="task-filters">
        <a-select v-model:value="filters.type" allow-clear placeholder="全部任务类型" :options="taskTypeOptions" />
        <a-select v-model:value="filters.status" allow-clear placeholder="全部状态" :options="taskStatusOptions" />
        <a-input-search v-model:value="filters.keyword" allow-clear placeholder="任务名称或错误原因" @search="applyFilters" />
        <a-button type="primary" @click="applyFilters">查询</a-button>
      </div>

      <a-table
        class="desktop-task-table"
        row-key="id"
        :columns="taskColumns"
        :data-source="tasks"
        :loading="loading"
        :pagination="false"
        @row-click="openTask"
      >
        <template #bodyCell="{ column, record }">
          <template v-if="column.key === 'title'">
            <button type="button" class="task-title-button" @click="openTask(record)">{{ record.title }}</button>
            <div class="task-id">{{ typeText(record.type) }} · {{ formatDate(record.createdAt) }}</div>
          </template>
          <template v-else-if="column.key === 'status'">
            <a-tag :color="statusColor(record.status)">{{ statusText(record.status) }}</a-tag>
          </template>
          <template v-else-if="column.key === 'counts'">
            <div class="task-counts-inline">
              <span class="success">{{ successCountLabel(record) }} {{ record.successCount }}</span>
              <span v-if="record.warningCount" class="warning">警告 {{ record.warningCount }}</span>
              <span v-if="record.failedCount" class="failure">失败 {{ record.failedCount }}</span>
              <span>等待 {{ record.pendingCount }}</span>
              <span v-if="record.skippedCount">{{ skippedCountLabel(record) }} {{ record.skippedCount }}</span>
              <span v-if="record.removedCount">{{ removedCountLabel(record) }} {{ record.removedCount }}</span>
            </div>
          </template>
          <template v-else-if="column.key === 'operation'">
            <a-space @click.stop>
              <a-button size="small" @click="openTask(record)">详情</a-button>
              <a-button v-if="canRetryTask(record)" size="small" @click="retryFailed(record)">重试失败项</a-button>
            </a-space>
          </template>
        </template>
      </a-table>

      <div class="mobile-task-list">
        <a-spin :spinning="loading">
          <a-empty v-if="!loading && tasks.length === 0" description="暂无任务" />
          <article v-for="task in tasks" :key="task.id" class="mobile-task-card" @click="openTask(task)">
            <header>
              <div>
                <strong>{{ task.title }}</strong>
                <span>{{ typeText(task.type) }} · {{ formatDate(task.createdAt) }}</span>
              </div>
              <a-tag :color="statusColor(task.status)">{{ statusText(task.status) }}</a-tag>
            </header>
            <div class="mobile-task-counts">
              <span>总数 {{ task.totalCount }}</span><span>{{ successCountLabel(task) }} {{ task.successCount }}</span>
              <span :class="{ failure: task.failedCount }">失败 {{ task.failedCount }}</span><span>等待 {{ task.pendingCount }}</span>
              <span v-if="task.removedCount">{{ removedCountLabel(task) }} {{ task.removedCount }}</span>
            </div>
            <div v-if="task.currentFile" class="current-file" :title="task.currentFile">当前：{{ task.currentFile }}</div>
            <a-button v-if="canRetryTask(task)" size="small" @click.stop="retryFailed(task)">重试失败项</a-button>
          </article>
        </a-spin>
      </div>

      <a-pagination
        v-if="taskTotal > filters.pageSize"
        class="task-pagination"
        :current="filters.pageIndex"
        :page-size="filters.pageSize"
        :total="taskTotal"
        show-less-items
        @change="changeTaskPage"
      />
    </a-card>

    <a-drawer
      v-model:visible="detailVisible"
      class="task-detail-drawer"
      placement="right"
      :width="drawerWidth"
      :title="selectedTask?.title || '任务详情'"
      destroy-on-close
    >
      <template v-if="selectedTask">
        <div class="detail-head">
          <div>
            <a-tag :color="statusColor(selectedTask.status)">{{ statusText(selectedTask.status) }}</a-tag>
            <span>{{ typeText(selectedTask.type) }} · {{ formatDate(selectedTask.createdAt) }}</span>
          </div>
          <a-space wrap>
            <a-button v-if="canRetryTask(selectedTask)" size="small" @click="retryFailed(selectedTask)">重试全部失败项</a-button>
            <a-button
              v-for="action in taskActions(selectedTask)"
              :key="action"
              size="small"
              :danger="action === 'cancel' || action === 'cleanup' || action === 'confirm-cleanup'"
              @click="runTaskAction(selectedTask, action)"
            >{{ actionText(action) }}</a-button>
          </a-space>
        </div>

        <div class="detail-count-grid">
          <div><span>总数</span><strong>{{ selectedTask.totalCount }}</strong></div>
          <div><span>{{ successCountLabel(selectedTask) }}</span><strong>{{ selectedTask.successCount }}</strong></div>
          <div><span>警告</span><strong>{{ selectedTask.warningCount }}</strong></div>
          <div><span>失败</span><strong class="failure">{{ selectedTask.failedCount }}</strong></div>
          <div><span>等待</span><strong>{{ selectedTask.pendingCount }}</strong></div>
          <div><span>{{ skippedCountLabel(selectedTask) }}</span><strong>{{ selectedTask.skippedCount }}</strong></div>
          <div v-if="selectedTask.removedCount"><span>{{ removedCountLabel(selectedTask) }}</span><strong>{{ selectedTask.removedCount }}</strong></div>
        </div>
        <div v-if="selectedTask.currentFile" class="detail-current" :title="selectedTask.currentFile">当前文件：{{ selectedTask.currentFile }}</div>
        <a-alert v-if="selectedTask.errorMessage" type="warning" show-icon :message="selectedTask.errorMessage" />

        <div class="item-filters">
          <a-select v-model:value="itemFilters.stage" allow-clear placeholder="全部阶段" :options="itemStageOptions" @change="resetItemFilters" />
          <a-select v-if="selectedTask.type !== 4" v-model:value="itemFilters.errorType" allow-clear placeholder="全部错误" :options="errorTypeOptions" @change="resetItemFilters" />
          <a-input-search v-model:value="itemFilters.keyword" allow-clear :placeholder="selectedTask.type === 4 ? '目录名称或错误原因' : '标题、博主或作品 ID'" @search="resetItemFilters" />
          <label v-if="selectedTask.type !== 4" class="skipped-switch"><a-switch v-model:checked="itemFilters.includeSkipped" size="small" @change="resetItemFilters" />显示跳过项</label>
        </div>

        <a-spin :spinning="itemsLoading">
          <a-empty v-if="!itemsLoading && taskItems.length === 0" description="没有符合条件的条目" />
          <a-list v-else :data-source="taskItems" class="task-item-list">
            <template #renderItem="{ item }">
              <a-list-item>
                <article class="task-item-card">
                  <header>
                    <div class="task-item-title">
                      <a-tag :color="stageColor(item.stage)">{{ stageText(item.stage) }}</a-tag>
                      <strong :title="item.videoTitle">{{ item.videoTitle || item.awemeId || item.videoId || '未命名条目' }}</strong>
                    </div>
                    <a-space class="task-item-actions" wrap>
                      <a-button v-if="item.canRetry" size="small" @click="retryItem(item)">重试</a-button>
                      <a-button
                        v-if="item.canRetryCleanup"
                        size="small"
                        :loading="cleanupRetryingId === item.id"
                        @click="retryCleanup(item)"
                      >重试清理旧文件</a-button>
                      <a-button v-if="item.canUnexclude && item.exclusionId" size="small" @click="openUnexclude([item.exclusionId])">取消排除</a-button>
                    </a-space>
                  </header>
                  <div class="task-item-meta">
                    <span v-if="item.author">博主：{{ item.author }}</span>
                    <span v-if="item.cookieName">账号：{{ item.cookieName }}</span>
                    <span>尝试：{{ item.attempts }}</span>
                    <span v-if="item.awemeId">作品：{{ item.awemeId }}</span>
                    <span v-if="item.sourceHost">来源：{{ item.sourceHost }}</span>
                    <span v-if="item.httpStatusCode">HTTP：{{ item.httpStatusCode }}</span>
                    <span v-if="item.retryAfter">重试：{{ formatDate(item.retryAfter) }}</span>
                  </div>
                  <div v-if="item.targetPath" class="current-file" :class="{ 'current-file--wrap': selectedTask.type === 4 }" :title="item.targetPath">目标：{{ item.targetPath }}</div>
                  <a-alert v-if="item.errorMessage" type="error" show-icon :message="item.errorMessage" />
                  <a-alert v-if="item.warningMessage" type="warning" show-icon :message="item.warningMessage" />
                  <a-alert
                    v-if="item.cleanupError"
                    type="warning"
                    show-icon
                    message="上次清理未完成"
                    :description="item.cleanupError"
                  />
                </article>
              </a-list-item>
            </template>
          </a-list>
        </a-spin>
        <a-pagination
          v-if="itemTotal > itemFilters.pageSize"
          class="task-pagination"
          :current="itemFilters.pageIndex"
          :page-size="itemFilters.pageSize"
          :total="itemTotal"
          show-less-items
          @change="loadItems"
        />
      </template>
    </a-drawer>

    <a-modal
      v-model:visible="unexcludeVisible"
      title="取消永久排除"
      ok-text="确认"
      cancel-text="取消"
      :confirm-loading="unexcluding"
      @ok="submitUnexclude"
    >
      <a-alert type="info" show-icon message="取消排除不会恢复已经删除的旧文件。" class="unexclude-alert" />
      <a-radio-group v-model:value="unexcludeMode" class="unexclude-options">
        <a-radio value="only">
          <strong>仅取消排除</strong>
          <span>视频会在后续正常同步重新发现。</span>
        </a-radio>
        <a-radio value="restore">
          <strong>取消排除并创建恢复任务</strong>
          <span>立即尝试使用保存的资料和抖音回源下载；过旧记录资料不足时仍会保留为已取消排除。</span>
        </a-radio>
      </a-radio-group>
    </a-modal>
    <FailedMigrationRecordRemovalModal ref="failedRemovalModal" @completed="onFailedRecordsRemoved" />
    <OpenListDirectoryRepairModal ref="directoryRepairModal" @changed="onDirectoryRepairChanged" />
  </div>
</template>

<script lang="ts" setup>
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue';
import { message, Modal } from 'ant-design-vue';
import dayjs from 'dayjs';
import { CloudSyncOutlined, DeleteOutlined, FilterOutlined, ReloadOutlined, SyncOutlined, ToolOutlined } from '@ant-design/icons-vue';
import { useApiStore } from '@/store';
import FailedMigrationRecordRemovalModal from '@/components/FailedMigrationRecordRemovalModal.vue';
import OpenListDirectoryRepairModal from '@/components/OpenListDirectoryRepairModal.vue';

interface TaskRow {
  id: string;
  type: number;
  status: number;
  title: string;
  totalCount: number;
  pendingCount: number;
  runningCount: number;
  successCount: number;
  warningCount: number;
  failedCount: number;
  skippedCount: number;
  removedCount: number;
  currentFile?: string;
  errorMessage?: string;
  createdAt: string;
  updatedAt: string;
  availableActions?: string[];
}

interface TaskItem {
  id: string;
  taskId: string;
  videoId?: string;
  awemeId?: string;
  videoTitle?: string;
  author?: string;
  cookieName?: string;
  targetPath?: string;
  stage: number;
  attempts: number;
  errorMessage?: string;
  warningMessage?: string;
  sourceHost?: string;
  httpStatusCode?: number;
  retryAfter?: string;
  exclusionId?: string;
  canRetry: boolean;
  canRetryCleanup: boolean;
  cleanupError?: string;
  canUnexclude: boolean;
}

const api = useApiStore();
const loading = ref(false);
const itemsLoading = ref(false);
const startingSync = ref(false);
const probingStorage = ref(false);
const cleanupRetryingId = ref('');
const tasks = ref<TaskRow[]>([]);
const taskTotal = ref(0);
const selectedTask = ref<TaskRow | null>(null);
const taskItems = ref<TaskItem[]>([]);
const itemTotal = ref(0);
const detailVisible = ref(false);
const unexcludeVisible = ref(false);
const unexcludeIds = ref<string[]>([]);
const unexcludeMode = ref<'only' | 'restore'>('only');
const unexcluding = ref(false);
const failedRemovalModal = ref<InstanceType<typeof FailedMigrationRecordRemovalModal> | null>(null);
const directoryRepairModal = ref<InstanceType<typeof OpenListDirectoryRepairModal> | null>(null);
const viewportWidth = ref(window.innerWidth);
const mobileFiltersOpen = ref(false);
const drawerWidth = computed(() => viewportWidth.value <= 768 ? '100%' : 780);
let pollTimer: number | undefined;
let pollBusy = false;

const summary = reactive<any>({ queued: 0, running: 0, waitingForStorage: 0, waitingForSource: 0, failed: 0, completed: 0, storageHealth: null, sourceHealth: [] });
const blockedSources = computed(() => (summary.sourceHealth || []).filter((source: any) =>
  source.requiresAuthorization || source.cooldownUntil || source.probePending));
const filters = reactive<any>({ type: undefined, status: undefined, keyword: '', pageIndex: 1, pageSize: 15 });
const itemFilters = reactive<any>({ stage: undefined, errorType: undefined, keyword: '', includeSkipped: false, pageIndex: 1, pageSize: 20 });

const taskTypeOptions = [
  { value: 0, label: '同步' }, { value: 1, label: '重新替换' },
  { value: 2, label: '取消排除恢复' }, { value: 3, label: '存储迁移' },
  { value: 4, label: '存储维护' },
];
const taskStatusOptions = [
  { value: 0, label: '排队' }, { value: 1, label: '运行中' }, { value: 2, label: '等待存储' },
  { value: 3, label: '完成' }, { value: 4, label: '部分失败' }, { value: 5, label: '失败' },
  { value: 6, label: '已中断' }, { value: 7, label: '暂停' }, { value: 8, label: '取消' },
  { value: 9, label: '清理中' }, { value: 10, label: '已清理' }, { value: 11, label: '已回滚' },
  { value: 12, label: '等待媒体来源' },
  { value: 13, label: '扫描中' }, { value: 14, label: '等待确认清理' },
];
const itemStageOptions = [
  { value: 0, label: '等待' }, { value: 1, label: '下载/上传' }, { value: 2, label: '校验' },
  { value: 3, label: '提交' }, { value: 4, label: '成功' }, { value: 5, label: '成功但有警告' },
  { value: 6, label: '失败' }, { value: 7, label: '跳过' }, { value: 8, label: '等待存储' },
  { value: 9, label: '已清理' }, { value: 10, label: '已回滚' }, { value: 11, label: '已取消' },
  { value: 12, label: '等待媒体来源' }, { value: 13, label: '记录已删除' },
  { value: 14, label: '检查目录' }, { value: 15, label: '已确认空目录' }, { value: 16, label: '非空，已保留' },
];
const errorTypeOptions = [
  { value: 1, label: '来源不可用' }, { value: 2, label: 'Cookie 失效' }, { value: 3, label: '存储不可用' },
  { value: 4, label: '完整性校验失败' }, { value: 5, label: '数据库提交失败' }, { value: 6, label: '任务中断' },
  { value: 7, label: '配置变化' }, { value: 8, label: '永久排除' }, { value: 9, label: '其他错误' },
  { value: 10, label: '来源返回 403' }, { value: 11, label: '来源请求受限' },
];
const taskColumns = [
  { title: '任务', key: 'title', dataIndex: 'title' },
  { title: '状态', key: 'status', width: 110 },
  { title: '条目统计', key: 'counts', width: 330 },
  { title: '操作', key: 'operation', width: 190 },
];

const typeText = (type: number) => taskTypeOptions.find(x => x.value === type)?.label || '未知任务';
const statusText = (status: number) => taskStatusOptions.find(x => x.value === status)?.label || String(status);
const stageText = (stage: number) => itemStageOptions.find(x => x.value === stage)?.label || String(stage);
const statusColor = (status: number) => status === 3 || status === 10 || status === 11 ? 'success'
  : status === 4 || status === 7 || status === 14 ? 'warning' : status === 5 || status === 6 || status === 8 ? 'error'
    : status === 2 || status === 12 ? 'orange' : 'processing';
const stageColor = (stage: number) => stage === 4 ? 'success' : stage === 5 ? 'warning'
  : stage === 6 ? 'error' : stage === 15 ? 'success' : stage === 7 || stage === 16 || (stage >= 9 && stage <= 13 && stage !== 12) ? 'default' : stage === 8 || stage === 12 ? 'orange' : 'processing';
const formatDate = (value?: string) => value ? dayjs(value).format('YYYY-MM-DD HH:mm:ss') : '-';
const sourceDescription = (source: any) => {
  if (source.requiresAuthorization) return source.lastError || '冷却后的自动探测仍返回 403，请更新 Cookie。保存后会自动安排一次探测。';
  const retry = source.cooldownUntil ? `预计 ${formatDate(source.cooldownUntil)} 自动探测。` : '等待自动探测。';
  return `${source.lastError || '抖音媒体来源暂时不可用。'} ${retry}`;
};
const successCountLabel = (task: TaskRow) => task.type === 4 ? '安全项' : '成功';
const skippedCountLabel = (task: TaskRow) => task.type === 4 ? '已保留' : '跳过';
const removedCountLabel = (task: TaskRow) => task.type === 4 ? '已删空目录' : '已删记录';
const canRetryTask = (task: TaskRow) => (task.availableActions || []).includes('retry-failed');
const taskActions = (task: TaskRow) => task.type === 1 || task.type === 3 || task.type === 4
  ? (task.availableActions || []).filter(x => x !== 'retry-failed') : [];
const actionText = (action: string) => ({ pause: '暂停', resume: '恢复', cancel: '取消', cleanup: '清理旧文件', rollback: '整批回滚', archive: '隐藏历史', 'confirm-cleanup': '确认清理空目录' } as Record<string, string>)[action] || action;

const requireSuccess = (response: any, fallback: string) => {
  if (!response || response.code !== 0) throw new Error(response?.message || fallback);
  return response.data;
};

const loadSummary = async () => Object.assign(summary, requireSuccess(await api.TaskSummary(), '获取任务摘要失败'));
const loadTasks = async (showLoading = true) => {
  if (showLoading) loading.value = true;
  try {
    const data = requireSuccess(await api.TaskList(filters), '获取任务列表失败');
    tasks.value = data.items || [];
    taskTotal.value = data.totalCount || 0;
    if (selectedTask.value) {
      const latest = tasks.value.find(x => x.id === selectedTask.value?.id && x.type === selectedTask.value?.type);
      if (latest) selectedTask.value = latest;
    }
    syncPolling();
  } finally { if (showLoading) loading.value = false; }
};

const refreshAll = async () => {
  try { await Promise.all([loadSummary(), loadTasks()]); }
  catch (error: any) { message.error(error?.message || '刷新失败'); }
};
const applyFilters = () => {
  filters.pageIndex = 1;
  if (viewportWidth.value <= 768) mobileFiltersOpen.value = false;
  loadTasks().catch(showError);
};
const changeTaskPage = (page: number) => { filters.pageIndex = page; loadTasks().catch(showError); };

const openTask = async (task: TaskRow) => {
  selectedTask.value = task;
  detailVisible.value = true;
  Object.assign(itemFilters, { stage: undefined, errorType: undefined, keyword: '', includeSkipped: false, pageIndex: 1 });
  try { await Promise.all([loadDetail(), loadItems(1)]); } catch (error: any) { showError(error); }
};
const loadDetail = async () => {
  if (!selectedTask.value) return;
  selectedTask.value = requireSuccess(await api.TaskDetail(selectedTask.value.type, selectedTask.value.id), '获取任务详情失败');
};
const loadItems = async (page = itemFilters.pageIndex) => {
  if (!selectedTask.value) return;
  itemFilters.pageIndex = page;
  itemsLoading.value = true;
  try {
    const data = requireSuccess(await api.TaskItems(selectedTask.value.type, selectedTask.value.id, itemFilters), '获取任务条目失败');
    taskItems.value = data.items || [];
    itemTotal.value = data.totalCount || 0;
  } finally { itemsLoading.value = false; }
};
const resetItemFilters = () => loadItems(1).catch(showError);

const startSync = async () => {
  startingSync.value = true;
  try {
    const data = requireSuccess(await api.StartTaskSync(), '启动同步失败');
    message.success(`已创建 ${data?.count || 0} 个同步任务`);
    await refreshAll();
  } catch (error: any) { showError(error); }
  finally { startingSync.value = false; }
};
const probeStorage = async () => {
  probingStorage.value = true;
  try {
    const data = requireSuccess(await api.ProbeTaskStorage(), '存储检测失败');
    message.success(data?.message || '存储检测通过');
    await refreshAll();
  } catch (error: any) { showError(error); }
  finally { probingStorage.value = false; }
};
const retryFailed = async (task: TaskRow) => {
  try {
    requireSuccess(await api.RetryTaskFailed(task.type, task.id), '提交重试失败');
    message.success('失败项已重新排队');
    await refreshAfterAction();
  } catch (error: any) { showError(error); }
};
const retryItem = async (item: TaskItem) => {
  if (!selectedTask.value) return;
  try {
    requireSuccess(await api.RetryTaskItem(selectedTask.value.type, selectedTask.value.id, item.id), '提交重试失败');
    message.success('条目已重新排队');
    await refreshAfterAction();
  } catch (error: any) { showError(error); }
};
const retryCleanup = (item: TaskItem) => {
  if (!selectedTask.value || cleanupRetryingId.value) return;
  const task = selectedTask.value;
  const execute = async () => {
    cleanupRetryingId.value = item.id;
    try {
      const data = requireSuccess(await api.RetryTaskItemCleanup(task.type, task.id, item.id), '重试清理失败');
      message.success(data?.message || '旧本地文件清理完成');
      await refreshAfterAction();
    } catch (error: any) { showError(error); }
    finally { cleanupRetryingId.value = ''; }
  };
  Modal.confirm({
    title: '确认重试清理旧文件？',
    content: '系统会再次验证数据库已指向 OpenList 且远端主媒体有效，只删除不再被本地记录引用的旧文件。不会重新下载视频。',
    okText: '验证并清理',
    cancelText: '取消',
    onOk: execute,
  });
};
const runTaskAction = (task: TaskRow, action: string) => {
  if (task.type === 4 && action === 'confirm-cleanup') {
    directoryRepairModal.value?.openConfirm(task.id);
    return;
  }
  const dangerous = action === 'cleanup' || action === 'rollback' || action === 'cancel' || action === 'archive';
  const execute = async () => {
    try {
      requireSuccess(await api.TaskAction(task.type, task.id, action), '任务操作失败');
      message.success(`${actionText(action)}操作已提交`);
      if (action === 'archive' && selectedTask.value?.id === task.id) {
        detailVisible.value = false;
        selectedTask.value = null;
      }
      await refreshAfterAction();
    } catch (error: any) { showError(error); }
  };
  if (!dangerous) return execute();
  const content = action === 'cleanup' ? '仅清理迁移成功项的旧本地文件；清理后不能回滚，失败项会保留。'
    : action === 'rollback' ? '将验证旧主媒体、恢复数据库并删除任务独占的远端文件。'
      : action === 'archive' ? '仅从任务中心隐藏该迁移历史，不删除视频记录、文件或迁移条目。'
        : task.type === 1 ? '取消尚未完成的替换并保留原版本；已成功替换的作品不会自动回滚。'
          : task.type === 4 ? '取消后已检查和已保留的目录状态不会丢失，可以稍后恢复任务。'
          : '已成功的迁移项不会自动回滚。';
  Modal.confirm({ title: `确认${actionText(action)}？`, content, onOk: execute });
};
const refreshAfterAction = async () => {
  await Promise.all([loadSummary(), loadTasks(false)]);
  if (selectedTask.value) await Promise.all([loadDetail(), loadItems(itemFilters.pageIndex)]);
};

const onFailedRecordsRemoved = async () => {
  await refreshAfterAction();
};

const onDirectoryRepairChanged = async () => {
  await refreshAfterAction();
};

const openUnexclude = (ids: string[]) => {
  unexcludeIds.value = ids;
  unexcludeMode.value = 'only';
  unexcludeVisible.value = true;
};
const submitUnexclude = async () => {
  unexcluding.value = true;
  try {
    const data = requireSuccess(await api.UnexcludeVideos(unexcludeIds.value, unexcludeMode.value === 'restore'), '取消排除失败');
    message.success(data.message || '已取消永久排除');
    unexcludeVisible.value = false;
    await refreshAfterAction();
  } catch (error: any) { showError(error); }
  finally { unexcluding.value = false; }
};

const hasActiveTask = () => tasks.value.some(task => task.status === 0 || task.status === 1 || task.status === 9 || task.status === 12 || task.status === 13);
const syncPolling = () => {
  if (hasActiveTask() && pollTimer === undefined) pollTimer = window.setInterval(pollActiveTasks, 3000);
  if (!hasActiveTask() && pollTimer !== undefined) { window.clearInterval(pollTimer); pollTimer = undefined; }
};
const pollActiveTasks = async () => {
  if (pollBusy || !hasActiveTask()) return;
  pollBusy = true;
  try { await refreshAfterAction(); } catch { /* foreground refresh reports errors; polling stays quiet */ }
  finally { pollBusy = false; }
};
const showError = (error: any) => message.error(error?.message || '操作失败');
const onResize = () => { viewportWidth.value = window.innerWidth; };

onMounted(() => {
  window.addEventListener('resize', onResize);
  refreshAll();
});
onBeforeUnmount(() => {
  window.removeEventListener('resize', onResize);
  if (pollTimer !== undefined) window.clearInterval(pollTimer);
});
</script>

<style scoped lang="less">
.task-center-page { display: grid; gap: 16px; padding: 16px; }
.task-hero { border-radius: 14px; }
.task-hero__content { display: flex; align-items: center; justify-content: space-between; gap: 20px; }
.task-hero h2 { margin: 0 0 6px; font-size: 24px; }
.task-hero p { margin: 0; color: #64748b; }
.task-actions { display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 8px; }
.storage-alert { margin-top: 16px; }
.summary-grid { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); gap: 12px; }
.summary-grid :deep(.ant-card) { height: 100%; border-radius: 12px; }
.storage-health-card__title { margin-bottom: 8px; color: rgba(0, 0, 0, 0.45); }
.storage-health-card__failures { display: block; margin-top: 8px; color: #cf1322; font-size: 12px; }
.task-list-card { border-radius: 14px; }
.task-filters { display: grid; grid-template-columns: 180px 180px minmax(240px, 1fr) auto; gap: 10px; margin-bottom: 16px; }
.task-title-button { padding: 0; border: 0; background: none; color: #1677ff; cursor: pointer; font-weight: 600; text-align: left; }
.task-id { margin-top: 4px; color: #94a3b8; font-size: 12px; }
.task-counts-inline { display: flex; flex-wrap: wrap; gap: 6px 12px; font-size: 13px; }
.success { color: #389e0d; }.warning { color: #d48806; }.failure { color: #cf1322 !important; }
.mobile-task-list { display: none; }
.task-pagination { margin-top: 18px; text-align: right; }
.detail-head { display: flex; justify-content: space-between; align-items: center; gap: 12px; margin-bottom: 16px; }
.detail-count-grid { display: grid; grid-template-columns: repeat(6, 1fr); gap: 8px; margin-bottom: 14px; }
.detail-count-grid > div { display: flex; flex-direction: column; gap: 4px; padding: 10px; border-radius: 10px; background: #f8fafc; text-align: center; }
.detail-count-grid span { color: #64748b; font-size: 12px; }.detail-count-grid strong { font-size: 18px; }
.detail-current,.current-file { overflow: hidden; margin: 8px 0; color: #64748b; font-size: 12px; text-overflow: ellipsis; white-space: nowrap; }
.current-file--wrap { overflow: visible; overflow-wrap: anywhere; text-overflow: clip; white-space: normal; line-height: 1.55; }
.item-filters { display: grid; grid-template-columns: 150px 160px minmax(210px, 1fr) auto; gap: 8px; align-items: center; margin: 20px 0 10px; }
.skipped-switch { display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
.task-item-list :deep(.ant-list-item) { padding: 8px 0; }
.task-item-card { width: 100%; padding: 12px; border: 1px solid #eef2f7; border-radius: 10px; }
.task-item-card header { display: flex; justify-content: space-between; gap: 12px; }
.task-item-actions { flex: 0 0 auto; }
.task-item-title { display: flex; align-items: center; min-width: 0; gap: 8px; }
.task-item-title strong { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.task-item-meta { display: flex; flex-wrap: wrap; gap: 5px 16px; margin: 8px 0; color: #64748b; font-size: 12px; }
.task-item-card :deep(.ant-alert) { margin-top: 8px; }
.unexclude-alert { margin-bottom: 14px; }
.unexclude-options { display: grid; gap: 14px; }
.unexclude-options :deep(.ant-radio-wrapper) { align-items: flex-start; white-space: normal; }
.unexclude-options strong,.unexclude-options span { display: block; }.unexclude-options span { margin-top: 3px; color: #64748b; }

@media (max-width: 1200px) {
  .summary-grid { grid-template-columns: repeat(3, 1fr); }
  .detail-count-grid { grid-template-columns: repeat(3, 1fr); }
}
@media (max-width: 768px) {
  .task-center-page { padding: 0; gap: 10px; }
  .task-hero,
  .task-list-card { border-radius: 16px; background: var(--mobile-card, #fff); }
  .task-hero :deep(.ant-card-body),
  .task-list-card :deep(.ant-card-body) { padding: 14px; }
  .task-hero__content { align-items: flex-start; flex-direction: column; }
  .task-hero h2 { font-size: 20px; }
  .task-hero p { font-size: 12px; line-height: 1.6; }
  .task-actions { display: grid; grid-template-columns: 1fr 1fr; width: 100%; }
  .task-actions :deep(.ant-btn) { width: 100%; min-height: 44px; }
  .storage-probe-action { grid-column: 1 / -1; grid-row: 1; }
  .summary-grid { grid-template-columns: repeat(2, 1fr); gap: 8px; }
  .summary-grid :deep(.ant-card-body) { padding: 12px; }
  .summary-grid :deep(.ant-statistic-title) { font-size: 11px; }
  .summary-grid :deep(.ant-statistic-content) { font-size: 22px; }
  .mobile-task-filter-trigger {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 100%;
    min-height: 44px;
    margin-bottom: 10px;
    gap: 8px;
    border: 1px solid var(--mobile-border, #e5e7eb);
    border-radius: 12px;
    background: #f7f2ff;
    color: #722ed1;
    font-weight: 600;
  }
  .task-filters { grid-template-columns: 1fr 1fr; }
  .task-filters :deep(.ant-input-search) { grid-column: 1 / -1; }
  .desktop-task-table { display: none; }.mobile-task-list { display: block; }
  .mobile-task-card { margin-bottom: 10px; padding: 14px; border: 1px solid var(--mobile-border, #eef2f7); border-radius: 14px; background: var(--mobile-card, #fff); box-shadow: 0 5px 18px rgba(15, 23, 42, 0.05); }
  .mobile-task-card header { display: flex; justify-content: space-between; gap: 8px; }
  .mobile-task-card header div { display: grid; min-width: 0; gap: 3px; }
  .mobile-task-card header strong { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .mobile-task-card header span { color: #94a3b8; font-size: 11px; }
  .mobile-task-counts { display: grid; grid-template-columns: 1fr 1fr; gap: 5px; margin: 12px 0; color: #475569; font-size: 12px; }
  .detail-head { align-items: flex-start; flex-direction: column; }
  .item-filters { grid-template-columns: 1fr 1fr; }
  .item-filters :deep(.ant-input-search),.skipped-switch { grid-column: 1 / -1; }
  .task-item-card header { align-items: flex-start; flex-direction: column; }
  .task-item-actions { width: 100%; }
  .task-item-actions :deep(.ant-btn) { min-height: 44px; }
  .task-detail-drawer :deep(.ant-drawer-body) { padding: 12px; }
}
</style>
