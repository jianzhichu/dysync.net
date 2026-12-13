<template>
  <div class="storage-repair">
    <h3>存储数据修复</h3>
    <p>扫描全部可见媒体存储及历史挂载目录，仅生成待确认清单。路径与大小修正、缺失作品记录删除、重复及未引用媒体删除，都需要在清单中确认后才执行。封面、NFO 和演员图片保留本地结构。</p>
    <p>修复前请在“抖音授权”中停止所有账号同步，并等待正在执行的任务及音频导出结束。</p>
    <a-button type="primary" :loading="starting || progress.running" @click="confirmStart">扫描并生成处理清单</a-button>
    <a-button v-if="progress.runId && !progress.running" class="records-button" @click="showRecords">查看清单与执行记录</a-button>
    <a-button v-if="progress.runId && !progress.running" danger class="records-button" @click="showUnreferenced">查看并删除未引用媒体</a-button>
    <p v-if="error" role="alert">{{ error }}</p>
    <a-modal :visible="starting || progress.running" title="正在修复存储数据，请等待完成" :closable="false" :mask-closable="false" :keyboard="false" :footer="null" :width="650">
      <a-progress :percent="progress.percent" status="active" />
      <p>{{ progress.message || '正在启动修复任务' }}</p>
      <p>已扫描 {{ progress.files }} 个文件 · 已核对 {{ progress.processed }} / {{ progress.total }} 条作品</p>
      <p v-if="progress.phase === 'hash'">同大小候选 {{ progress.hashCandidates || 0 }} 个 · 完整校验 {{ progress.hashedFiles || 0 }} 个 · 已读取 {{ gib(progress.hashBytesRead) }} / {{ gib(progress.hashBytesTotal) }} GiB · 分段采样 {{ gib(progress.sampleBytesRead) }} GiB</p>
      <p>修复 {{ progress.repaired }} 条 · 删除重复副本 {{ progress.deleted }} 个 · 未解决 {{ progress.unresolved }} 条 · 异常 {{ progress.errors }} 项</p>
      <p>已删除未引用媒体 {{ progress.unreferencedDeleted || 0 }} 个（{{ gib(progress.unreferencedDeletedBytes) }} GiB）</p>
      <p v-if="error" role="alert">{{ error }}，正在重新获取进度，请等待。</p>
    </a-modal>
    <a-modal v-model:visible="recordsVisible" :title="progress.phase === 'failed' ? '存储修复未完成' : '存储修复记录'" :width="1100" :footer="null">
      <p>{{ progress.message }}</p>
      <p>待确认 {{ progress.pending || 0 }} 项 · 已删除缺失作品记录 {{ progress.removedRecords || 0 }} 条</p>
      <p>已删除未引用媒体 {{ progress.unreferencedDeleted || 0 }} 个（{{ gib(progress.unreferencedDeletedBytes) }} GiB）</p>
      <a-alert v-if="progress.unreferencedPending" type="warning" show-icon message="未引用不代表重复。删除前请核对文件路径；缩略图和 NFO 会保留。" />
      <p>修复 {{ progress.repaired }} 条 · 删除重复副本 {{ progress.deleted }} 个（{{ (progress.duplicateBytes / 1073741824).toFixed(2) }} GiB 文件长度）· 未解决 {{ progress.unresolved }} 条 · 异常 {{ progress.errors }} 项</p>
      <details><summary>扫描目录</summary><div v-for="root in progress.roots" :key="root">{{ root }}</div></details>
      <div class="record-filters">
        <a-select v-model:value="filterAction" aria-label="筛选修复结果" style="min-width: 210px" @change="applyFilters">
          <a-select-option value="">全部结果</a-select-option>
          <a-select-option value="pending">待确认</a-select-option>
          <a-select-option value="completed">已完成</a-select-option>
          <a-select-option value="incomplete">未完成</a-select-option>
        </a-select>
        <a-checkbox v-model:checked="unreferencedOnly" @change="applyFilters">只看未引用文件</a-checkbox>
        <a-input-search v-model:value="filterKeyword" aria-label="搜索修复记录" placeholder="搜索作品、记录 ID、路径或原因" allow-clear enter-button="搜索" style="flex: 1; min-width: 240px" @search="applyFilters" />
        <a-button @click="resetFilters">重置</a-button>
      </div>
      <div v-if="canConfirm" class="record-filters">
        <a-button :disabled="!selected.length" @click="confirmExecute(false)">执行已勾选 {{ selected.length }} 项</a-button>
        <a-button type="primary" :disabled="(progress.pending || 0) <= (progress.unreferencedPending || 0) && !progress.confirmedExecution" @click="confirmExecute(true)">{{ progress.confirmedExecution ? '确认继续执行' : '确认执行全部修复项（不含未引用媒体）' }}</a-button>
        <a-button danger :disabled="!progress.unreferencedPending" @click="confirmExecute(true, undefined, true)">删除全部未引用媒体（{{ progress.unreferencedPending || 0 }}）</a-button>
        <span>两个“全部”按钮分别处理对应类型，包含所有分页及筛选之外的项目。</span>
      </div>
      <p v-if="error" role="alert">{{ error }}</p>
      <a-spin :spinning="recordsLoading">
      <div class="records-scroll">
        <table><thead><tr><th>结果 / 作品</th><th>修复前 / 删除文件</th><th>修复后 / 保留文件</th></tr></thead><tbody>
          <tr v-for="item in records.items" :key="item.id"><td><input v-if="canConfirm && item.action.startsWith('plan_') && !item.done" v-model="selected" type="checkbox" :value="item.id" aria-label="选择处理项" /> {{ item.done ? '已处理：' : '' }}{{ actions[item.action] || item.action }}<div>{{ item.title }}</div><small>{{ item.message }}</small><div v-if="canConfirm && item.action === 'plan_orphan' && !item.done"><a-button danger size="small" @click="confirmExecute(false, item)">永久删除此文件</a-button></div></td><td><pre>{{ pretty(item.before) }}</pre></td><td><pre>{{ pretty(item.after) }}</pre></td></tr>
          <tr v-if="!records.items.length"><td colspan="3">没有符合条件的修复记录</td></tr>
        </tbody></table>
      </div>
      </a-spin>
      <a-pagination :current="page" :page-size="pageSize" :total="records.total" :show-size-changer="true" :page-size-options="['10', '20', '50', '100']" :show-total="(total: number) => `共 ${total} 条`" @change="changeRecordsPage" />
    </a-modal>
  </div>
</template>
<script setup lang="ts">
import { computed, ref, onMounted, onUnmounted } from 'vue';
import { onBeforeRouteLeave } from 'vue-router';
import { Modal } from 'ant-design-vue';
import http from '@/store/http';
import type { Response } from '@/types';
interface Progress { runId?: string; phase: string; running: boolean; percent: number; message: string; files: number; total: number; processed: number; repaired: number; deleted: number; duplicateBytes: number; unresolved: number; errors: number; roots: string[]; hashCandidates?: number; hashedFiles?: number; hashBytesRead?: number; hashBytesTotal?: number; sampleBytesRead?: number; pending?: number; removedRecords?: number; confirmedExecution?: boolean }
interface Log { id: string; action: string; title: string; message: string; before: string; after: string; done: boolean }
interface Progress { unreferencedDeleted?: number; unreferencedDeletedBytes?: number; unreferencedPending?: number }
const progress = ref<Progress>({ phase: 'idle', running: false, percent: 0, message: '', files: 0, total: 0, processed: 0, repaired: 0, deleted: 0, duplicateBytes: 0, unresolved: 0, errors: 0, roots: [] });
const starting = ref(false); const recordsVisible = ref(false); const error = ref(''); const page = ref(1);
const pageSize = ref(20); const filterAction = ref(''); const filterKeyword = ref(''); const appliedKeyword = ref(''); const recordsLoading = ref(false);
const records = ref<{ total: number; items: Log[] }>({ total: 0, items: [] });
const unreferencedOnly = ref(false);
const selected = ref<string[]>([]);
const canConfirm = computed(() => !progress.value.running && (['preview', 'complete'].includes(progress.value.phase) || (progress.value.phase === 'failed' && progress.value.confirmedExecution)));
const actions: Record<string, string> = { repaired: '已修复', audio_repaired: '音频引用已修复', delete_pending: '删除状态待核对', deleted: '已删除重复文件', unresolved: '未解决', record_error: '记录读取失败', hash_error: '校验失败', scan_error: '扫描失败', delete_error: '删除失败', retained_readonly: '只读保留', retained: '保留', alias: '同一文件的挂载别名', error: '失败' };
Object.assign(actions, { plan_update: '修正路径与大小', plan_audio: '修正音频引用与大小', plan_remove: '删除缺失作品数据库记录', plan_cleanup: '清理缺失封面、分片及失效引用', plan_drop: '删除无法定位或有歧义的作品记录（保留文件）', plan_file: '删除重复媒体文件', apply_error: '执行失败' });
const gib = (bytes?: number) => ((bytes || 0) / 1073741824).toFixed(2);
Object.assign(actions, { plan_orphan: '待删除未引用媒体', orphan_deleted: '已删除未引用媒体', orphan_retained: '未引用媒体删除未执行' });
Object.assign(actions, { plan_update: '更新文件位置和大小', plan_audio: '更新音频位置和大小', plan_remove: '移除文件已丢失的作品记录', plan_cleanup: '清理失效的封面和分片记录', plan_drop: '移除无法确认文件位置的作品记录（保留文件）', plan_file: '删除重复文件', plan_orphan: '删除未引用文件', orphan_retained: '文件未删除', alias: '同一文件的多个入口，已保留', retained_readonly: '文件只读，已保留' });
let timer: ReturnType<typeof setTimeout> | undefined; let disposed = false; let observedRunning = false; let request = 0; let statusKnown = false;
let recordsRequest = 0;
function pretty(value: string) { if (!value) return ''; try { return JSON.stringify(JSON.parse(value), null, 2); } catch { return value; } }
async function loadRecords(index = 1) {
  const sequence = ++recordsRequest; recordsLoading.value = true;
  try {
    const params = new URLSearchParams({ pageIndex: String(index), pageSize: String(pageSize.value), action: filterAction.value, keyword: appliedKeyword.value, unreferencedOnly: String(unreferencedOnly.value) });
    const r = await http.request<any, Response<{ total: number; items: Log[]; pageIndex: number; pageSize: number }>>(`/api/config/storage/repair/logs?${params}`, 'get');
    if (disposed || sequence !== recordsRequest) return;
    if (r.code !== 0) throw new Error(r.message);
    records.value = r.data; page.value = r.data.pageIndex; pageSize.value = r.data.pageSize; error.value = '';
  }
  catch (e: any) { if (!disposed && sequence === recordsRequest) error.value = e?.message || '无法读取修复记录'; }
  finally { if (!disposed && sequence === recordsRequest) recordsLoading.value = false; }
}
function applyFilters() { appliedKeyword.value = filterKeyword.value.trim(); void loadRecords(1); }
function resetFilters() { filterAction.value = ''; filterKeyword.value = ''; unreferencedOnly.value = false; applyFilters(); }
function changeRecordsPage(index: number, size: number) { const resized = size !== pageSize.value; pageSize.value = size; void loadRecords(resized ? 1 : index); }
async function showRecords() { recordsVisible.value = true; await loadRecords(); }
async function showUnreferenced() { filterAction.value = 'pending'; unreferencedOnly.value = true; filterKeyword.value = ''; appliedKeyword.value = ''; selected.value = []; recordsVisible.value = true; await loadRecords(1); }
function schedulePoll(delay = 1500) {
  clearTimeout(timer);
  if (!disposed) timer = setTimeout(poll, delay);
}
async function poll() {
  clearTimeout(timer); timer = undefined;
  const sequence = ++request;
  try {
    if (starting.value) return;
    const r = await http.request<any, Response<Progress>>('/api/config/storage/repair', 'get');
    if (disposed || sequence !== request || starting.value) return;
    if (r.code !== 0) throw new Error(r.message);
    progress.value = r.data; statusKnown = true; error.value = '';
    if (progress.value.running) observedRunning = true;
    else if (observedRunning) { observedRunning = false; await showRecords(); }
  } catch (e: any) { if (!disposed && sequence === request) error.value = e?.message || '无法读取进度'; }
  finally { if (!disposed && sequence === request && (starting.value || progress.value.running || !statusKnown)) schedulePoll(); }
}
async function start() {
  clearTimeout(timer); timer = undefined; statusKnown = false;
  starting.value = true; recordsVisible.value = false; error.value = ''; request++; recordsRequest++; filterAction.value = ''; filterKeyword.value = ''; appliedKeyword.value = '';
  selected.value = [];
  unreferencedOnly.value = false;
  try { const r = await http.request<any, Response<Progress>>('/api/config/storage/repair', 'post'); statusKnown = true; if (r.code !== 0) throw new Error(r.message); progress.value = r.data; observedRunning = r.data.running; }
  catch (e: any) { error.value = e?.message || '无法启动修复'; }
  finally { starting.value = false; if (progress.value.running || !statusKnown) schedulePoll(0); }
}
function confirmStart() {
  Modal.confirm({ title: '确认已停止所有同步任务？', content: '请先停止所有账号同步并等待当前任务退出。此次仅扫描并生成处理清单，不修改作品数据或删除文件。', okText: '已停止，开始扫描', cancelText: '返回', onOk: start });
}
function confirmExecute(all: boolean, item?: Log, onlyUnreferenced = false) {
  const ids = item ? [item.id] : [...selected.value];
  Modal.confirm({ title: onlyUnreferenced ? `永久删除全部 ${progress.value.unreferencedPending || 0} 个未引用媒体？` : item ? '永久删除此未引用媒体？' : all ? '确认执行全部修复项？' : `确认执行勾选的 ${ids.length} 项？`, content: onlyUnreferenced ? '包含所有分页及筛选之外的待删除未引用视频／音频。未引用不代表重复，文件将永久删除，无法恢复。保留缩略图、NFO。请保持所有同步任务停止。' : item ? `${item.before}。文件将永久删除，无法恢复。执行前会再次核对数据库引用，请保持所有同步任务停止。` : '请保持所有同步任务停止。所选项目可能包含路径与大小修改、清理缺失封面和分片引用、永久删除重复媒体、删除异常作品数据库记录。勾选执行还可能包含所选未引用媒体。永久删除的媒体无法恢复。全部修复不包含未引用媒体。', okText: item || onlyUnreferenced ? '永久删除' : '确认执行', cancelText: '取消', onOk: async () => {
    starting.value = true; statusKnown = false; clearTimeout(timer); request++; recordsRequest++; error.value = '';
    try {
      const r = await http.request<any, Response<Progress>>('/api/config/storage/repair/confirm', 'post_json', { runId: progress.value.runId, all, ids, onlyUnreferenced });
      if (r.code !== 0) throw new Error(r.message);
      progress.value = r.data; observedRunning = r.data.running; recordsVisible.value = false; selected.value = []; statusKnown = true;
    } catch (e: any) { error.value = e?.message || '无法执行处理项'; }
    finally { starting.value = false; schedulePoll(0); }
  } });
}
onBeforeRouteLeave(() => !starting.value && !progress.value.running);
onMounted(poll); onUnmounted(() => { disposed = true; request++; recordsRequest++; clearTimeout(timer); });
</script>
<style scoped>
.storage-repair { margin-top: 24px; padding-top: 18px; border-top: 1px solid #e5e7eb; }
.storage-repair p { color: #777; } .records-button { margin-left: 8px; }
.records-scroll { max-height: 60vh; overflow: auto; margin: 16px 0; }
.record-filters { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 16px; }
table { border-collapse: collapse; width: 100%; min-width: 700px; } th, td { padding: 10px; text-align: left; vertical-align: top; border-bottom: 1px solid #ddd; max-width: 370px; overflow-wrap: anywhere; }
pre { white-space: pre-wrap; overflow-wrap: anywhere; font-size: 12px; } small { color: #777; }
</style>
