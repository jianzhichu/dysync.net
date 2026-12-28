<template>
  <div class="library-page">
    <div class="library-head">
      <div>
        <h2>视频库管理</h2>
        <p>先看清单，确认后再动文件与记录；每一步都会写操作日志，可回滚。</p>
      </div>
      <a-button :loading="loadingOverview" @click="loadOverview">刷新概览</a-button>
    </div>

    <div class="stat-row">
      <div class="stat-card"><span>作品记录</span><b>{{ overview.videoCount ?? '-' }}</b></div>
      <div class="stat-card"><span>作者数</span><b>{{ overview.authorCount ?? '-' }}</b></div>
      <div class="stat-card warn"><span>文件缺失</span><b>{{ overview.missingCount ?? '-' }}</b></div>
      <div class="stat-card"><span>待确认改名</span><b>{{ overview.renameCandidateCount ?? '-' }}</b></div>
      <div class="stat-card"><span>记录占用</span><b>{{ formatSize(overview.totalSize) }}</b></div>
    </div>

    <a-tabs v-model:activeKey="activeTab">
      <a-tab-pane key="authors" tab="作者改名">
        <a-alert type="info" show-icon message="作者归属只认作者 ID（抖音 uid），昵称只是显示。下面是同一作者 ID 下出现过多个昵称的记录，统一后会回写作品记录与关注列表，并可按新名字整理目录。" />
        <a-table
          class="library-table"
          :columns="renameColumns"
          :data-source="renameRows"
          :loading="loadingRenames"
          :pagination="{ pageSize: 10 }"
          row-key="authorId"
          size="small"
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
      </a-tab-pane>

      <a-tab-pane key="structure" tab="存储结构整理">
        <a-alert type="info" show-icon message="仅整理收藏、喜欢、关注三类；合集、短剧、自定义收藏夹与自定义作者目录不自动迁移。整理过程会暂停其它库操作，建议先停掉同步任务。" />
        <div class="form-row">
          <span class="form-label">整理方式</span>
          <a-radio-group v-model:value="planForm.mode">
            <a-radio value="author">按作者建子目录</a-radio>
            <a-radio value="month">按发布年月建子目录</a-radio>
            <a-radio value="flat">全部平铺到根目录</a-radio>
          </a-radio-group>
        </div>
        <div class="form-row">
          <span class="form-label">文件名模板</span>
          <a-input
            v-model:value="planForm.fileNameTemplate"
            allow-clear
            placeholder="留空表示不改文件名，例如：{author}-{title}-{resolution}"
            style="max-width: 520px"
          />
          <span class="form-tip">变量：{author} {title} {id} {date} {year} {month} {resolution}</span>
        </div>
        <div class="form-row">
          <a-space>
            <a-button :loading="planning" @click="loadPlan">生成预览</a-button>
            <a-popconfirm
              :title="'确认执行这 ' + (plan?.readyCount || 0) + ' 条调整？将真实移动目录、重命名文件并更新数据库。'"
              ok-text="执行"
              cancel-text="取消"
              :disabled="!plan || plan.readyCount === 0"
              @confirm="applyPlan"
            >
              <a-button type="primary" :disabled="!plan || plan.readyCount === 0" :loading="applying">
                执行调整（{{ plan?.readyCount || 0 }}）
              </a-button>
            </a-popconfirm>
            <a-input
              v-model:value="rollbackBatchId"
              placeholder="填入批次号可回滚"
              allow-clear
              style="width: 240px"
            />
            <a-button :disabled="!rollbackBatchId" :loading="rollingBack" @click="rollback">回滚该批次</a-button>
          </a-space>
        </div>

        <div v-if="plan" class="plan-summary">
          共 {{ plan.total }} 条：可执行 {{ plan.readyCount }}，无需调整 {{ plan.unchangedCount }}，跳过 {{ plan.skipCount }}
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
                {{ statusText[record.status] || record.status }}
              </a-tag>
            </template>
          </template>
        </a-table>
      </a-tab-pane>

      <a-tab-pane key="duplicates" tab="重复清理">
        <a-alert
          type="warning"
          show-icon
          message="清理不会物理删除：被清理的作品目录会移到保存根目录下的 _library_recycle/批次号，同时删除记录并登记抑制，避免下次同步重新下载。目录被多个作品共用或与保留项同目录的行会自动跳过。"
        />
        <div class="form-row">
          <a-space>
            <a-button type="primary" :loading="scanning" @click="scanDuplicates">扫描重复</a-button>
            <a-button
              danger
              :disabled="!duplicateGroups.length"
              :loading="cleaning"
              @click="confirmCleanAll"
            >
              清理全部组的非保留项
            </a-button>
            <span v-if="duplicateScan" class="form-tip">
              扫描 {{ duplicateScan.scannedVideos }} 条，哈希计算 {{ duplicateScan.hashedVideos }} 条，缺失 {{ duplicateScan.missingVideos }} 条，
              重复 {{ duplicateScan.groupCount }} 组，可释放约 {{ formatSize(duplicateScan.reclaimableBytes) }}
            </span>
          </a-space>
        </div>

        <div v-for="group in duplicateGroups" :key="group.key" class="dup-group">
          <div class="dup-head">
            <a-tag :color="group.level === 'aweme_id' ? 'blue' : 'purple'">{{ group.level }}</a-tag>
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
              <span class="dup-path">{{ it.folder }}</span>
              <span v-if="it.missing" class="dup-missing">文件缺失</span>
              <span v-if="keepSelections[group.key] === it.videoId" class="dup-keep">保留</span>
            </label>
          </div>
        </div>
        <a-empty v-if="duplicateScan && !duplicateGroups.length" description="未发现重复" />
      </a-tab-pane>
    </a-tabs>
  </div>
</template>

<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue';
import { message, Modal } from 'ant-design-vue';
import http from '@/store/http';

const activeTab = ref('authors');
const loadingOverview = ref(false);
const overview = reactive<any>({});

const loadingRenames = ref(false);
const renameRows = ref<any[]>([]);
const applyingAuthor = ref('');
const renameColumns = [
  { title: '作者 ID', dataIndex: 'authorId', key: 'authorId', width: 220 },
  { title: '当前名', dataIndex: 'currentName', key: 'currentName', width: 160 },
  { title: '曾用名', key: 'previousNames', width: 220 },
  { title: '作品数', dataIndex: 'videoCount', key: 'videoCount', width: 90 },
  { title: '最近同步', key: 'lastSyncTime', width: 170 },
  { title: '操作', key: 'action', width: 150 },
];

const planForm = reactive({ mode: 'author', fileNameTemplate: '' });
const planning = ref(false);
const applying = ref(false);
const plan = ref<any>(null);
const lastBatchId = ref('');
const rollbackBatchId = ref('');
const rollingBack = ref(false);
const planColumns = [
  { title: '标题', dataIndex: 'title', key: 'title', ellipsis: true, width: 220 },
  { title: '作者', dataIndex: 'author', key: 'author', width: 130 },
  { title: '旧目录', dataIndex: 'oldFolder', key: 'oldFolder', ellipsis: true, width: 240 },
  { title: '新目录', dataIndex: 'newFolder', key: 'newFolder', ellipsis: true, width: 240 },
  { title: '状态', dataIndex: 'status', key: 'status', width: 90 },
  { title: '原因', dataIndex: 'reason', key: 'reason', ellipsis: true, width: 160 },
];
const statusText: Record<string, string> = { ready: '可执行', unchanged: '无需调整', skip: '跳过' };

const scanning = ref(false);
const cleaning = ref(false);
const duplicateScan = ref<any>(null);
const duplicateGroups = ref<any[]>([]);
const keepSelections = reactive<Record<string, string>>({});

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

async function loadRenames() {
  loadingRenames.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/author-renames', 'get');
    renameRows.value = res.data || [];
  } catch (err: any) {
    message.error(err?.message || '加载改名列表失败');
  } finally {
    loadingRenames.value = false;
  }
}

async function applyAuthorRename(record: any) {
  applyingAuthor.value = record.authorId;
  try {
    const res: any = await http.request<string, any>('/api/library/author-renames/apply', 'post_json', {
      authorId: record.authorId,
      newName: record.currentName,
    });
    const data = res.data || {};
    message.success(`已更新 ${data.updatedVideos || 0} 条记录，迁移 ${data.movedFolders || 0} 个目录`);
    await Promise.all([loadRenames(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '应用改名失败');
  } finally {
    applyingAuthor.value = '';
  }
}

async function loadPlan() {
  planning.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/plan', 'post_json', {
      mode: planForm.mode,
      fileNameTemplate: planForm.fileNameTemplate,
    });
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
    const res: any = await http.request<string, any>('/api/library/apply', 'post_json', {
      mode: planForm.mode,
      fileNameTemplate: planForm.fileNameTemplate,
    });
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
    const res: any = await http.request<string, any>('/api/library/rollback', 'post_json', {
      batchId: rollbackBatchId.value,
    });
    const data = res.data || {};
    message.success(`回滚完成：成功 ${data.succeeded || 0}，失败 ${data.failed || 0}`);
    await Promise.all([loadPlan(), loadOverview()]);
  } catch (err: any) {
    message.error(err?.message || '回滚失败');
  } finally {
    rollingBack.value = false;
  }
}

async function scanDuplicates() {
  scanning.value = true;
  try {
    const res: any = await http.request<string, any>('/api/library/duplicates/scan', 'post_json', {});
    duplicateScan.value = res.data || null;
    duplicateGroups.value = res.data?.groups || [];
    Object.keys(keepSelections).forEach((key) => delete keepSelections[key]);
    for (const group of duplicateGroups.value) {
      keepSelections[group.key] = group.recommendKeepVideoId || group.items?.[0]?.videoId || '';
    }
  } catch (err: any) {
    message.error(err?.message || '扫描失败');
  } finally {
    scanning.value = false;
  }
}

function confirmCleanAll() {
  const groups = duplicateGroups.value
    .map((group) => ({
      keepVideoId: keepSelections[group.key],
      removeVideoIds: (group.items || [])
        .map((x: any) => x.videoId)
        .filter((id: string) => id !== keepSelections[group.key]),
    }))
    .filter((group) => group.keepVideoId && group.removeVideoIds.length > 0);

  if (!groups.length) {
    message.info('没有可清理的组');
    return;
  }

  let total = groups.reduce((sum, group) => sum + group.removeVideoIds.length, 0);
  Modal.confirm({
    title: '确认清理重复项',
    content: `将把 ${total} 条非保留作品的目录移入各保存根目录下的 _library_recycle 目录，删除对应记录并登记抑制。确认继续？`,
    okText: '确认清理',
    okType: 'danger',
    cancelText: '取消',
    onOk: async () => {
      cleaning.value = true;
      try {
        const res: any = await http.request<string, any>('/api/library/duplicates/clean', 'post_json', { groups });
        const data = res.data || {};
        message.success(`清理完成：成功 ${data.cleaned || 0}，跳过 ${data.skipped || 0}，失败 ${data.failed || 0}`);
        await scanDuplicates();
        await loadOverview();
      } catch (err: any) {
        message.error(err?.message || '清理失败');
      } finally {
        cleaning.value = false;
      }
    },
  });
}

onMounted(() => {
  loadOverview();
  loadRenames();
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
.form-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
  margin: 12px 0;
}
.form-label {
  color: #5a6677;
  font-size: 13px;
  min-width: 72px;
}
.form-tip {
  color: #8a95a5;
  font-size: 12px;
}
.plan-summary {
  margin-bottom: 8px;
  color: #48566a;
  font-size: 13px;
}
.batch-tip {
  margin-left: 12px;
  color: #8a95a5;
}
.library-table {
  margin-top: 8px;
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
</style>
