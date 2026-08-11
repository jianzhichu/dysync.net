<template>
  <a-modal
    v-model:visible="visible"
    class="failed-record-modal"
    title="删除全部迁移失败视频记录"
    ok-text="确认删除记录"
    cancel-text="取消"
    :confirm-loading="removing"
    :ok-button-props="{ danger: true, disabled: loading || !preview?.canExecute }"
    destroy-on-close
    @ok="submit"
  >
    <a-spin :spinning="loading">
      <div class="failed-record-content">
        <a-alert
          type="warning"
          show-icon
          message="影响全部历史迁移任务"
          description="只删除匹配的视频数据库记录。旧本地文件、已上传的 WebDAV 文件和永久排除设置都不会被删除。"
        />

        <div v-if="preview" class="failed-record-stats">
          <div><span>失败条目</span><strong>{{ preview.failedItemCount }}</strong></div>
          <div><span>涉及视频</span><strong>{{ preview.distinctVideoCount }}</strong></div>
          <div class="danger"><span>将删除记录</span><strong>{{ preview.eligibleRecordCount }}</strong></div>
          <div><span>记录已不存在</span><strong>{{ preview.alreadyMissingCount }}</strong></div>
          <div><span>已变化，跳过</span><strong>{{ preview.changedRecordCount }}</strong></div>
          <div><span>永久排除，跳过</span><strong>{{ preview.permanentlyExcludedCount }}</strong></div>
          <div v-if="preview.invalidSnapshotCount"><span>快照损坏，跳过</span><strong>{{ preview.invalidSnapshotCount }}</strong></div>
        </div>

        <a-alert
          v-for="error in preview?.errors || []"
          :key="`error-${error}`"
          type="error"
          show-icon
          :message="error"
        />
        <a-alert
          v-for="warning in preview?.warnings || []"
          :key="`warning-${warning}`"
          type="info"
          show-icon
          :message="warning"
        />
        <p class="failed-record-footnote">
          删除后不会立即创建下载任务。仍可被当前授权账号和同步范围扫描到的作品，会随着系统下一次正常同步重新下载到当前存储。
        </p>
      </div>
    </a-spin>
  </a-modal>
</template>

<script lang="ts" setup>
import { ref } from 'vue';
import { message } from 'ant-design-vue';
import { useApiStore } from '@/store';

interface FailedRecordPreview {
  canExecute: boolean;
  failedItemCount: number;
  distinctVideoCount: number;
  eligibleRecordCount: number;
  alreadyMissingCount: number;
  changedRecordCount: number;
  permanentlyExcludedCount: number;
  invalidSnapshotCount: number;
  confirmationToken?: string;
  errors?: string[];
  warnings?: string[];
}

const emit = defineEmits<{ (event: 'completed', result: any): void }>();
const api = useApiStore();
const visible = ref(false);
const loading = ref(false);
const removing = ref(false);
const preview = ref<FailedRecordPreview | null>(null);

const requireSuccess = (response: any, fallback: string) => {
  if (!response || response.code !== 0) throw new Error(response?.message || fallback);
  return response.data;
};

const loadPreview = async () => {
  loading.value = true;
  try {
    preview.value = requireSuccess(await api.StorageMigrationFailedRecordsPreview(), '获取迁移失败记录摘要失败');
  } catch (error: any) {
    preview.value = null;
    message.error(error?.message || '获取迁移失败记录摘要失败');
  } finally {
    loading.value = false;
  }
};

const open = async () => {
  visible.value = true;
  preview.value = null;
  await loadPreview();
};

const submit = async () => {
  if (!preview.value?.canExecute || !preview.value.confirmationToken) return;
  removing.value = true;
  try {
    const result = requireSuccess(
      await api.RemoveStorageMigrationFailedRecords(preview.value.confirmationToken),
      '删除迁移失败视频记录失败',
    );
    message.success(result?.message || '迁移失败视频记录已处理');
    visible.value = false;
    emit('completed', result);
  } catch (error: any) {
    message.error(error?.message || '删除迁移失败视频记录失败');
    await loadPreview();
  } finally {
    removing.value = false;
  }
};

defineExpose({ open });
</script>

<style scoped>
.failed-record-content {
  display: grid;
  gap: 12px;
}

.failed-record-stats {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 10px;
}

.failed-record-stats > div {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: 3px;
  padding: 12px;
  border: 1px solid var(--border-color, #e8e8e8);
  border-radius: 12px;
  background: var(--component-background, #fff);
}

.failed-record-stats span {
  color: var(--text-color-secondary, #666);
  font-size: 12px;
}

.failed-record-stats strong {
  font-size: 21px;
  line-height: 1.2;
}

.failed-record-stats .danger strong {
  color: #cf1322;
}

.failed-record-footnote {
  margin: 0;
  color: var(--text-color-secondary, #666);
  font-size: 13px;
  line-height: 1.65;
}

@media (max-width: 640px) {
  .failed-record-stats {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }

  .failed-record-stats > div {
    padding: 11px;
  }
}
</style>

<style>
.failed-record-modal {
  width: min(640px, calc(100vw - 24px)) !important;
  max-width: none;
}

@media (max-width: 640px) {
  .failed-record-modal .ant-modal-body {
    max-height: calc(100dvh - 190px);
    overflow-y: auto;
    padding: 16px;
    overscroll-behavior: contain;
  }

  .failed-record-modal .ant-modal-footer {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 10px;
  }

  .failed-record-modal .ant-modal-footer .ant-btn {
    min-height: 42px;
    margin: 0;
  }
}
</style>
