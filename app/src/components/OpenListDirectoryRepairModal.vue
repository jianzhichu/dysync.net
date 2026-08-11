<template>
  <a-modal
    v-model:visible="visible"
    :title="mode === 'confirm' ? '确认清理异常目录' : '扫描 OpenList 异常目录'"
    :width="680"
    :ok-text="mode === 'confirm' ? '清理已确认的空目录' : '创建扫描任务'"
    cancel-text="取消"
    :confirm-loading="submitting"
    :ok-button-props="{ danger: mode === 'confirm', disabled: okDisabled }"
    wrap-class-name="directory-repair-modal"
    @ok="submit"
  >
    <a-spin :spinning="loading">
      <template v-if="mode === 'preflight'">
        <p class="repair-intro">
          修复因目录大小写不一致产生的时间后缀目录。系统会先逐个检查，只把确认为空的目录交给你二次确认。
        </p>

        <a-alert
          v-if="preflight?.errors?.length"
          type="error"
          show-icon
          message="当前不能创建扫描任务"
          :description="preflight.errors.join('；')"
        />

        <dl v-if="preflight" class="repair-facts">
          <div>
            <dt>请求目录</dt>
            <dd>{{ preflight.requestedPath || '-' }}</dd>
          </div>
          <div>
            <dt>实际目录</dt>
            <dd>{{ preflight.canonicalPath || '尚未识别' }}</dd>
          </div>
          <div>
            <dt>候选目录</dt>
            <dd><strong>{{ preflight.candidateCount || 0 }}</strong> 个</dd>
          </div>
        </dl>

        <a-alert
          v-if="preflight?.canStart"
          class="repair-notice"
          type="info"
          show-icon
          message="创建任务只会开始检查，不会立即删除"
          description="候选名称必须严格匹配时间后缀格式；规范目录、非空目录和不匹配目录都不会删除。扫描完成后还需要再次确认。"
        />
      </template>

      <template v-else-if="detail?.task">
        <p class="repair-intro">
          扫描已结束。下面只有“确认空目录”会进入清理；每个目录在删除前还会再次检查一次。
        </p>
        <dl class="repair-counts">
          <div><dt>候选</dt><dd>{{ detail.task.totalCount }}</dd></div>
          <div><dt>确认空目录</dt><dd class="safe-count">{{ detail.task.emptyCount }}</dd></div>
          <div><dt>非空保留</dt><dd>{{ detail.task.skippedCount }}</dd></div>
          <div><dt>检查失败</dt><dd class="failure-count">{{ detail.task.failedCount }}</dd></div>
          <div><dt>已不存在</dt><dd>{{ detail.task.missingCount }}</dd></div>
        </dl>
        <a-alert
          type="warning"
          show-icon
          message="这是不可逆的目录删除操作"
          description="只删除复检后仍为空的时间后缀目录，不删除视频记录、规范目录或任何媒体文件。失败和非空目录会原样保留。"
        />
        <label class="confirmation-field">
          <span>输入“清理空目录”以确认</span>
          <a-input v-model:value="confirmationText" autocomplete="off" placeholder="清理空目录" />
        </label>
      </template>
    </a-spin>
  </a-modal>
</template>

<script lang="ts" setup>
import { computed, ref } from 'vue';
import { message } from 'ant-design-vue';
import { useApiStore } from '@/store';

const emit = defineEmits<{ (event: 'changed'): void }>();
const api = useApiStore();
const visible = ref(false);
const loading = ref(false);
const submitting = ref(false);
const mode = ref<'preflight' | 'confirm'>('preflight');
const preflight = ref<any>(null);
const detail = ref<any>(null);
const taskId = ref('');
const confirmationText = ref('');

const requireSuccess = (response: any, fallback: string) => {
  if (!response || response.code !== 0) throw new Error(response?.message || fallback);
  return response.data;
};

const okDisabled = computed(() => loading.value || submitting.value || (mode.value === 'preflight'
  ? !preflight.value?.canStart
  : !detail.value?.canConfirmCleanup || confirmationText.value !== '清理空目录'));

const open = async () => {
  visible.value = true;
  mode.value = 'preflight';
  preflight.value = null;
  detail.value = null;
  confirmationText.value = '';
  loading.value = true;
  try {
    preflight.value = requireSuccess(
      await api.OpenListDirectoryRepairPreflight('/collect/Kk'),
      '异常目录预检失败',
    );
  } catch (error: any) {
    message.error(error?.message || '异常目录预检失败');
  } finally {
    loading.value = false;
  }
};

const openConfirm = async (id: string) => {
  visible.value = true;
  mode.value = 'confirm';
  taskId.value = id;
  detail.value = null;
  confirmationText.value = '';
  loading.value = true;
  try {
    detail.value = requireSuccess(await api.OpenListDirectoryRepairDetail(id), '获取目录扫描结果失败');
  } catch (error: any) {
    message.error(error?.message || '获取目录扫描结果失败');
  } finally {
    loading.value = false;
  }
};

const submit = async () => {
  if (okDisabled.value) return;
  submitting.value = true;
  try {
    if (mode.value === 'preflight') {
      const created = requireSuccess(await api.CreateOpenListDirectoryRepair({
        logicalPath: preflight.value.requestedPath,
        configurationFingerprint: preflight.value.configurationFingerprint,
      }), '创建目录扫描任务失败');
      message.success(`已创建扫描任务，共 ${created?.task?.totalCount ?? preflight.value.candidateCount} 个候选目录`);
    } else {
      requireSuccess(await api.ConfirmOpenListDirectoryRepair(
        taskId.value,
        detail.value.confirmationToken,
      ), '提交目录清理失败');
      message.success('空目录清理任务已提交');
    }
    visible.value = false;
    emit('changed');
  } catch (error: any) {
    message.error(error?.message || '操作失败');
    if (mode.value === 'confirm') await openConfirm(taskId.value);
  } finally {
    submitting.value = false;
  }
};

defineExpose({ open, openConfirm });
</script>

<style scoped lang="less">
.repair-intro { max-width: 68ch; margin: 0 0 18px; color: #475569; line-height: 1.7; }
.repair-facts { display: grid; gap: 0; margin: 16px 0; border: 1px solid #e5e7eb; border-radius: 12px; overflow: hidden; }
.repair-facts > div { display: grid; grid-template-columns: 104px minmax(0, 1fr); gap: 12px; padding: 12px 14px; background: #fff; }
.repair-facts > div + div { border-top: 1px solid #eef2f7; }
.repair-facts dt { color: #64748b; }
.repair-facts dd { min-width: 0; margin: 0; overflow-wrap: anywhere; color: #0f172a; }
.repair-notice { margin-top: 16px; }
.repair-counts { display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 8px; margin: 16px 0; }
.repair-counts > div { padding: 11px 8px; border-radius: 12px; background: #f8fafc; text-align: center; }
.repair-counts dt { color: #64748b; font-size: 12px; }
.repair-counts dd { margin: 3px 0 0; color: #0f172a; font-size: 20px; font-weight: 650; }
.repair-counts .safe-count { color: #237804; }
.repair-counts .failure-count { color: #b42318; }
.confirmation-field { display: grid; gap: 7px; margin-top: 18px; color: #334155; font-weight: 600; }

@media (max-width: 600px) {
  .repair-facts > div { grid-template-columns: 82px minmax(0, 1fr); padding: 11px 10px; }
  .repair-counts { grid-template-columns: repeat(2, 1fr); }
  .repair-counts > div:first-child { grid-column: 1 / -1; }
  :global(.directory-repair-modal .ant-modal) { width: calc(100% - 20px) !important; max-width: none; margin: 10px auto; top: 0; padding-bottom: 10px; }
  :global(.directory-repair-modal .ant-modal-body) { max-height: calc(100vh - 160px); overflow-y: auto; padding: 18px 16px; }
  :global(.directory-repair-modal .ant-modal-footer) { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
  :global(.directory-repair-modal .ant-modal-footer .ant-btn) { min-height: 44px; margin: 0; }
}
</style>
