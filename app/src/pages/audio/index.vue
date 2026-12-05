<template>
  <div ref="pageElement" class="audio-exports" :style="availableHeight !== undefined ? { height: `${availableHeight}px` } : undefined">
    <div class="audio-query-panel">
      <div class="audio-query-fields">
        <label class="audio-author-filter">作者：<AuthorAutocomplete v-model:value="filters.author" source="audio" placeholder="输入作者名称" @pressEnter="search" /></label>
        <label>标题：<a-input v-model:value="filters.title" placeholder="请输入视频标题" allow-clear @pressEnter="search" /></label>
        <label>格式：<a-select v-model:value="filters.format"><a-select-option value="">全部</a-select-option><a-select-option value="m4a">M4A</a-select-option><a-select-option value="mp3">MP3</a-select-option></a-select></label>
        <label>状态：<a-select v-model:value="filters.status"><a-select-option value="">全部</a-select-option><a-select-option v-for="(item, key) in statuses" :key="key" :value="key">{{ item.label }}</a-select-option></a-select></label>
      </div>
      <div class="audio-query-actions">
        <a-button type="primary" @click="search">
          <SearchOutlined />查询
        </a-button>
        <a-button @click="reset">重置</a-button>
        <a-button :loading="loading" @click="load">
          <ReloadOutlined />刷新
        </a-button>
      </div>
    </div>
    <a-table class="audio-record-table" size="small" bordered row-key="id" :columns="columns" :data-source="records" :loading="loading" :pagination="pagination" table-layout="fixed" :scroll="{ x: 780, y: '100%' }" @change="changePage">
      <template #bodyCell="{ column, record }">
        <template v-if="column.key === 'audioName'">
          <button type="button" class="audio-name" :title="audioName(record)" @click="showDetails(record)">{{ audioName(record) }}</button>
        </template>
        <template v-else-if="column.key === 'status'">
          <a-tag :color="statuses[record.status]?.color">{{ statuses[record.status]?.label || record.status }}</a-tag>

        </template>
        <template v-else-if="column.key === 'createdAt'">{{ dayjs(record.createdAt).format('YYYY-MM-DD HH:mm:ss') }}</template>
        <template v-else-if="column.key === 'fileSize'">{{ record.fileSize ? (record.fileSize / 1024 / 1024).toFixed(1) + ' MB' : '—' }}</template>
        <template v-else-if="column.key === 'action'">
          <div class="audio-operation-actions">
            <a-tooltip title="试听"><a-button type="text" shape="circle" :disabled="record.status !== 'completed'" aria-label="试听音频" @click="preview(record)">
                <PlayCircleOutlined />
              </a-button></a-tooltip>
            <a-tooltip title="下载"><a-button type="text" shape="circle" :disabled="record.status !== 'completed'" :loading="downloading === record.id" aria-label="下载音频" @click="download(record)">
                <DownloadOutlined />
              </a-button></a-tooltip>
            <a-tooltip title="重新导出"><a-button type="text" shape="circle" :disabled="record.status === 'queued' || record.status === 'processing'" aria-label="重新导出" @click="reExport(record)">
                <SyncOutlined />
              </a-button></a-tooltip>
          </div>
        </template>
      </template>
      <template #emptyText>暂无音频导出记录</template>
    </a-table>
    <a-modal v-model:visible="detailsVisible" title="音频详情" :footer="null" :width="760" centered :body-style="{ maxHeight: 'calc(100vh - 160px)', overflowY: 'auto' }" wrap-class-name="audio-detail-modal">
      <a-descriptions v-if="detailRecord" class="audio-details" bordered :column="1" size="small">
        <a-descriptions-item label="作者">{{ detailRecord.author || '—' }}</a-descriptions-item>
        <a-descriptions-item label="音频名称">{{ audioName(detailRecord) }}</a-descriptions-item>
        <a-descriptions-item label="原视频标题">{{ detailRecord.videoTitle || '—' }}</a-descriptions-item>
        <a-descriptions-item label="格式">{{ detailRecord.format.toUpperCase() }}</a-descriptions-item>
        <a-descriptions-item label="创建时间">{{ dayjs(detailRecord.createdAt).format('YYYY-MM-DD HH:mm:ss') }}</a-descriptions-item>
        <a-descriptions-item label="完成时间">{{ detailRecord.completedAt ? dayjs(detailRecord.completedAt).format('YYYY-MM-DD HH:mm:ss') : '—' }}</a-descriptions-item>
        <a-descriptions-item label="状态"><a-tag :color="statuses[detailRecord.status]?.color">{{ statuses[detailRecord.status]?.label || detailRecord.status }}</a-tag></a-descriptions-item>
        <a-descriptions-item label="文件大小">{{ detailRecord.fileSize ? (detailRecord.fileSize / 1024 / 1024).toFixed(1) + ' MB' : '—' }}</a-descriptions-item>
        <a-descriptions-item label="保存路径">
          <div class="audio-detail-path"><span class="audio-detail-path-text">{{ detailRecord.outputPath || '默认目录（旧记录）' }}</span>
          <a-button v-if="detailRecord.outputPath" type="link" size="small" @click="copyPath(detailRecord.outputPath)">复制</a-button></div>
        </a-descriptions-item>
        <a-descriptions-item v-if="detailRecord.error" label="失败原因"><span class="audio-detail-error">{{ detailRecord.error }}</span></a-descriptions-item>
      </a-descriptions>
    </a-modal>
    <a-modal v-model:visible="previewVisible" title="音频试听" :footer="null" destroy-on-close @cancel="closePreview">
      <p class="audio-preview-name">{{ previewRecord ? audioName(previewRecord) : '' }}</p>
      <a-spin v-if="previewLoading" tip="正在加载音频…" />
      <a-alert v-else-if="previewError" type="error" show-icon :message="previewError" />
      <audio v-else-if="previewUrl" ref="audioPlayer" :src="previewUrl" controls autoplay preload="metadata" class="audio-preview-player" @error="previewError = '浏览器无法播放此音频，请下载后播放'" />
    </a-modal>
    <AudioExportModal v-model:visible="exportVisible" :video-id="selected?.videoId" :export-id="selected?.id" :title="selected?.videoTitle" :initial-format="selected?.format" :initial-file-name="selected?.fileName" @submitted="search" />
  </div>
</template>
<script setup lang="ts">
import { computed, onMounted, onUnmounted, reactive, ref } from 'vue';
import dayjs from 'dayjs';
import axios, { CancelTokenSource } from 'axios';
import { message } from 'ant-design-vue';
import { SearchOutlined, ReloadOutlined, DownloadOutlined, SyncOutlined, PlayCircleOutlined } from '@ant-design/icons-vue';
import AudioExportModal from '@/components/audio/AudioExportModal.vue';
import AuthorAutocomplete from '@/components/AuthorAutocomplete.vue';
import { listAudioExports, downloadAudioExport, fetchAudioExport } from '@/utils/audioExport';
import type { AudioExportRecord } from '@/utils/audioExport';
import { useUnbounded } from '@/utils/useTheme';
import { useAvailablePageHeight } from '@/utils/useAvailablePageHeight';
useUnbounded();
const { pageElement, availableHeight } = useAvailablePageHeight();
const records = ref<AudioExportRecord[]>([]);
const filters = reactive({ author: '', title: '', status: '', format: '' });
let appliedFilters = { ...filters };
let revision = 0;
const exportVisible = ref(false),
  selected = ref<AudioExportRecord>();
const page = ref(1),
  pageSize = ref(10),
  total = ref(0),
  loading = ref(false),
  downloading = ref('');
const statuses: Record<string, { label: string; color: string }> = {
  queued: { label: '排队中', color: 'default' },
  processing: { label: '处理中', color: 'processing' },
  completed: { label: '成功', color: 'success' },
  failed: { label: '失败', color: 'error' },
};
const columns = [
  { title: '作者', dataIndex: 'author', ellipsis: true, width: 130 },
  { title: '音频名称', key: 'audioName', ellipsis: true },
  { title: '时间', key: 'createdAt', width: 180 },
  { title: '状态', key: 'status', width: 100 },
  { title: '文件大小', key: 'fileSize', width: 100 },
  { title: '操作', key: 'action', width: 135 },
];
const detailsVisible = ref(false);
const detailSnapshot = ref<AudioExportRecord>();
const detailRecord = computed(() => records.value.find(record => record.id === detailSnapshot.value?.id) || detailSnapshot.value);
function audioName(record: AudioExportRecord) {
  return record.fileName || record.outputPath?.replace(/\\/g, '/').split('/').pop() || `${record.videoTitle || '音频'}.${record.format}`;
}
function showDetails(record: AudioExportRecord) {
  detailSnapshot.value = record;
  detailsVisible.value = true;
}
const pagination = computed(() => ({
  current: page.value,
  pageSize: pageSize.value,
  total: total.value,
  showSizeChanger: true,
  pageSizeOptions: ['10', '20', '50', '100'],
  showTotal: (n: number) => `共 ${n} 条`,
}));
let disposed = false;
async function load() {
  if (loading.value || disposed) return;
  const requestedPage = page.value,
    requestedSize = pageSize.value,
    requestedRevision = revision;
  loading.value = true;
  try {
    const result = await listAudioExports(requestedPage, requestedSize, appliedFilters);
    if (
      !disposed &&
      requestedPage === page.value &&
      requestedSize === pageSize.value &&
      requestedRevision === revision
    ) {
      records.value = result.data.records;
      total.value = result.data.total;
    }
  } catch (error: any) {
    if (!disposed) message.error(error?.message || '加载导出记录失败');
  } finally {
    loading.value = false;
    // Only follow up when a user changed the query during the pending request.
    if (!disposed && (requestedPage !== page.value || requestedSize !== pageSize.value || requestedRevision !== revision))
      void load();
  }
}
function search() {
  appliedFilters = { ...filters };
  revision++;
  page.value = 1;
  load();
}
function reset() {
  Object.assign(filters, { author: '', title: '', status: '', format: '' });
  search();
}
function changePage(p: { current: number; pageSize: number }) {
  page.value = p.pageSize === pageSize.value ? p.current : 1;
  pageSize.value = p.pageSize;
  load();
}
function reExport(record: AudioExportRecord) {
  selected.value = record;
  exportVisible.value = true;
}
async function copyPath(path?: string) {
  if (!path) return;
  try {
    const { default: Clipboard } = await import('clipboard');
    Clipboard.copy(path);
    message.success('保存路径已复制');
  } catch {
    message.error('复制失败，请手动复制保存路径');
  }
}
async function download(record: AudioExportRecord) {
  downloading.value = record.id;
  try {
    await downloadAudioExport(record);
  } catch {
    message.error('下载失败，音频文件可能已不存在');
  } finally {
    downloading.value = '';
  }
}
const previewVisible = ref(false), previewLoading = ref(false), previewUrl = ref(''), previewError = ref('');
const previewRecord = ref<AudioExportRecord>();
const audioPlayer = ref<HTMLAudioElement>();
let previewController: CancelTokenSource | undefined;
let previewRevision = 0;
function closePreview() {
  previewRevision++;
  previewController?.cancel();
  previewController = undefined;
  audioPlayer.value?.pause();
  if (audioPlayer.value) {
    audioPlayer.value.removeAttribute('src');
    audioPlayer.value.load();
  }
  if (previewUrl.value) URL.revokeObjectURL(previewUrl.value);
  previewUrl.value = '';
  previewLoading.value = false;
  previewVisible.value = false;
  previewRecord.value = undefined;
}
async function preview(record: AudioExportRecord) {
  if (record.status !== 'completed') return;
  closePreview();
  const version = previewRevision;
  previewRecord.value = record;
  previewVisible.value = true;
  previewLoading.value = true;
  previewError.value = '';
  previewController = axios.CancelToken.source();
  try {
    const blob = await fetchAudioExport(record, previewController.token);
    if (disposed || version !== previewRevision) return;
    previewUrl.value = URL.createObjectURL(blob);
  } catch {
    if (!disposed && version === previewRevision) previewError.value = '音频加载失败，文件可能已不存在，请刷新后重试';
  } finally {
    if (version === previewRevision) previewLoading.value = false;
  }
}
onMounted(load);
onUnmounted(() => {
  disposed = true;
  closePreview();
});
</script>
<style scoped>
.audio-preview-name { overflow-wrap: anywhere; }
.audio-preview-player { width: 100%; }
.audio-name {
  display: block;
  width: 100%;
  border: 0;
  padding: 0;
  background: transparent;
  color: #1890ff;
  font: inherit;
  text-align: left;
  cursor: pointer;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.audio-name:hover { text-decoration: underline; }
.audio-name:focus-visible { outline: 2px solid currentColor; outline-offset: 2px; }
.audio-details :deep(.ant-descriptions-view > table) { table-layout: fixed; width: 100%; }
.audio-details :deep(.ant-descriptions-item-label) {
  box-sizing: border-box;
  width: 120px;
  white-space: nowrap;
  vertical-align: top;
  padding: 12px 16px;
}
.audio-details :deep(.ant-descriptions-item-content) {
  padding: 12px 16px;
  line-height: 1.6;
  overflow-wrap: anywhere;
  word-break: break-word;
  white-space: normal;
}
.audio-detail-path { display: flex; align-items: flex-start; gap: 8px; }
.audio-detail-path-text { min-width: 0; flex: 1; }
.audio-detail-path :deep(.ant-btn) { flex: none; padding: 0 4px; }
.audio-detail-error { white-space: pre-wrap; }
@media (max-width: 600px) {
  .audio-details :deep(.ant-descriptions-item-label) { width: 100px; padding: 10px 12px; }
  .audio-details :deep(.ant-descriptions-item-content) { padding: 10px 12px; }
}
.audio-detail-error { color: #ff4d4f; }
html.dark-mode .audio-name { color: #69b1ff; }
html.dark-mode .audio-details :deep(.ant-descriptions-item-label) { background: #202037; color: #e8e9ef; }
html.dark-mode .audio-details :deep(.ant-descriptions-item-content) { background: #1b1b31; color: #e8e9ef; }
html.dark-mode .audio-details :deep(.ant-descriptions-view), html.dark-mode .audio-details :deep(.ant-descriptions-row), html.dark-mode .audio-details :deep(.ant-descriptions-item-label), html.dark-mode .audio-details :deep(.ant-descriptions-item-content) { border-color: #45475f; }
:global(html.dark-mode .audio-detail-modal .ant-modal-content), :global(html.dark-mode .audio-detail-modal .ant-modal-header) { background: #1b1b31; }
:global(html.dark-mode .audio-detail-modal .ant-modal-title), :global(html.dark-mode .audio-detail-modal .ant-modal-close) { color: #e8e9ef; }
.audio-exports {
  display: flex;
  flex-direction: column;
  min-height: 360px;
  box-sizing: border-box;
  padding: 16px 24px;
}
.audio-record-table {
  display: flex;
  flex-direction: column;
  flex: 1 1 0;
  min-height: 0;
}
.audio-record-table :deep(.ant-spin-nested-loading),
.audio-record-table :deep(.ant-spin-container),
.audio-record-table :deep(.ant-table),
.audio-record-table :deep(.ant-table-container) {
  display: flex;
  flex-direction: column;
  flex: 1 1 0;
  min-height: 0;
}
.audio-record-table :deep(.ant-table-header),
.audio-record-table :deep(.ant-table-pagination) {
  flex: 0 0 auto;
}
.audio-record-table :deep(.ant-table-body) {
  flex: 1 1 0;
  min-height: 0;
  max-height: none !important;
  overflow: auto !important;
}
.audio-query-panel {
  display: flex;
  align-items: center;
  gap: 16px;
  flex-wrap: wrap;
  flex: 0 0 auto;
  margin-bottom: 16px;
  padding: 20px;
  border: 1px solid #eef0f4;
  border-radius: 16px;
  background: #fff;
  box-shadow: 0 2px 6px #00000008;
}
.audio-query-fields {
  flex: 1 1 660px;
  min-width: 0;
  display: grid;
  grid-template-columns: minmax(150px, 180px) minmax(180px, 1fr) 120px 140px;
  gap: 16px;
}
.audio-query-fields label {
  display: flex;
  align-items: center;
  gap: 8px;
  white-space: nowrap;
  color: #606b7b;
}
.audio-query-fields :deep(.ant-input-affix-wrapper),
.audio-query-fields :deep(.ant-select),
.audio-query-fields .author-autocomplete {
  flex: 1;
  min-width: 0;
}
.audio-query-actions {
  flex: 0 0 auto;
  display: flex;
  align-items: center;
  gap: 10px;
  margin-left: auto;
}
.audio-description {
  margin-right: auto;
  color: #888;
}
.audio-operation-actions {
  display: flex;
  justify-content: center;
  gap: 4px;
}
.audio-operation-actions :deep(.ant-btn) {
  width: 28px;
  height: 28px;
  padding: 0;
  color: #7539ef;
}
.audio-path {
  display: block;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}
.failure {
  display: block;
  max-width: 140px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: #ff4d4f;
}
html.dark-mode .audio-query-panel {
  background: #1b1b31;
  border-color: #34364c;
  box-shadow: none;
}
html.dark-mode .audio-query-fields label {
  color: #d8d9e2;
}
html.dark-mode .audio-query-actions {
  border-color: #34364c;
}
html.dark-mode .audio-description {
  color: #a5a8bb;
}
html.dark-mode .audio-operation-actions :deep(.ant-btn) {
  color: #b197fc;
}
html.dark-mode .audio-record-table :deep(.ant-table) {
  background: #1b1b31;
  color: #e8e9ef;
}
html.dark-mode .audio-record-table :deep(.ant-table-thead > tr > th) {
  background: #202037;
  color: #e8e9ef;
  border-color: #34364c;
}
html.dark-mode .audio-record-table :deep(.ant-table-tbody > tr > td) {
  background: #1b1b31;
  border-color: #34364c;
}
html.dark-mode .audio-record-table :deep(.ant-table-tbody > tr:hover > td) {
  background: #282842;
}
html.dark-mode .audio-record-table :deep(.ant-table-container),
html.dark-mode .audio-record-table :deep(.ant-table-cell) {
  border-color: #34364c !important;
}
html.dark-mode .audio-query-panel :deep(.ant-input-affix-wrapper),
html.dark-mode .audio-query-panel :deep(.ant-input),
html.dark-mode .audio-query-panel :deep(.ant-select-selector) {
  background: #202037;
  color: #e8e9ef;
  border-color: #45475f;
}
html.dark-mode .audio-query-panel :deep(.ant-input::placeholder) {
  color: #a0a3b7;
}
html.dark-mode .audio-query-panel :deep(.ant-input-affix-wrapper > .ant-input) {
  background: transparent;
}
html.dark-mode .audio-query-panel :deep(.ant-input-affix-wrapper:hover),
html.dark-mode .audio-query-panel :deep(.ant-select:not(.ant-select-disabled):hover .ant-select-selector),
html.dark-mode .audio-query-actions :deep(.ant-btn-default:hover) {
  border-color: #9c78ed;
}
html.dark-mode .audio-query-panel :deep(.ant-select-arrow),
html.dark-mode .audio-query-panel :deep(.ant-input-clear-icon) {
  color: #a5a8bb;
}
html.dark-mode .audio-query-actions :deep(.ant-btn-default) {
  background: #202037;
  color: #e8e9ef;
  border-color: #45475f;
}
html.dark-mode .audio-record-table :deep(.ant-pagination-item),
html.dark-mode .audio-record-table :deep(.ant-pagination-item-link),
html.dark-mode .audio-record-table :deep(.ant-select-selector) {
  background: #202037;
  color: #e8e9ef;
  border-color: #45475f;
}
html.dark-mode .audio-record-table :deep(.ant-pagination-item a),
html.dark-mode .audio-record-table :deep(.ant-pagination-total-text) {
  color: #e8e9ef;
}
html.dark-mode .audio-record-table :deep(.ant-pagination-item-active) {
  border-color: #9c78ed;
  background: #32254b;
}
html.dark-mode .audio-record-table :deep(.ant-pagination-item-active a) {
  color: #d0b7ff;
}
@media (max-width: 1000px) {
  .audio-query-fields {
    flex-basis: 100%;
    grid-template-columns: minmax(130px, 1fr) minmax(160px, 1.4fr) 110px 120px;
  }
}
@media (max-width: 600px) {
  .audio-exports {
    padding: 12px;
  }
  .audio-query-fields {
    grid-template-columns: 1fr 1fr;
  }
  .audio-query-actions {
    flex-wrap: wrap;
  }
  .audio-description {
    width: 100%;
  }
}
</style>
