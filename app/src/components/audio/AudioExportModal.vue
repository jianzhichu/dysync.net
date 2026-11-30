<template>
  <a-modal :visible="visible" title="导出音频" ok-text="确认导出" cancel-text="取消" :confirm-loading="submitting || checking" :closable="!submitting" :mask-closable="!submitting" :cancel-button-props="{ disabled: submitting }" @cancel="emit('update:visible', false)" @ok="submit">
    <p>{{ title || '所选视频' }}</p>
    <a-alert v-if="history.length" type="warning" show-icon message="该视频已有导出记录" :description="exportId ? '确认后覆盖当前记录。新音频导出成功后替换旧文件，改名或更换格式也不会新增记录；原视频保留。' : '同一视频、同一格式直接覆盖原记录；新音频导出成功后替换旧文件，原视频保留。'" style="margin-bottom: 16px" />
    <a-alert v-if="checkError" type="error" :message="checkError" style="margin-bottom: 16px" />
    <div class="audio-export-name">
      <label for="audio-export-file-name">文件名称（可选）</label>
      <a-input id="audio-export-file-name" v-model:value="fileName" :disabled="submitting || checking" :maxlength="120" allow-clear placeholder="留空使用原视频文件名" />
      <p class="audio-export-help">无需填写扩展名，系统按所选格式自动添加。同名文件会被覆盖；同视频、同格式改名后，导出成功才清理旧文件。</p>
    </div>
    <a-radio-group v-model:value="format" :disabled="submitting || checking">
      <a-radio value="m4a">M4A（推荐）</a-radio><a-radio value="mp3">MP3</a-radio>
    </a-radio-group>
    <p class="audio-export-help">M4A 优先直接提取音轨，不兼容时转为 AAC；MP3 重新编码。提交后可在“音频导出”查看进度和下载。</p>
  </a-modal>
</template>
<script setup lang="ts">
import { ref, watch } from 'vue';
import { message } from 'ant-design-vue';
import { audioExportHistory, createAudioExport } from '@/utils/audioExport';
import type { AudioExportRecord } from '@/utils/audioExport';
const props = defineProps<{ visible: boolean; videoId?: string; exportId?: string; title?: string; initialFormat?: string; initialFileName?: string }>();
const emit = defineEmits(['update:visible', 'submitted']);
const fileName = ref('');
const format = ref('m4a'), submitting = ref(false), checking = ref(false), checkError = ref('');
const history = ref<AudioExportRecord[]>([]);
let generation = 0;
watch(() => [props.visible, props.videoId], async () => {
  const version = ++generation;
  if (!props.visible || !props.videoId) return;
  fileName.value = props.initialFileName?.replace(/\.(mp3|m4a)$/i, '') || '';
  format.value = props.initialFormat || 'm4a'; history.value = []; checkError.value = ''; checking.value = true;
  try {
    const result = await audioExportHistory(props.videoId);
    if (version === generation) history.value = result.data;
  } catch { if (version === generation) checkError.value = '读取已有记录失败，请关闭后重试'; }
  finally { if (version === generation) checking.value = false; }
});
async function submit() {
  if (!props.videoId || submitting.value || checking.value || checkError.value) return;
  submitting.value = true;
  try {
    await createAudioExport(props.videoId, format.value, history.value.length > 0, fileName.value, props.exportId);
    emit('update:visible', false); emit('submitted');
    message.success('已加入导出任务，请到“音频导出”查看');
  } catch (error: any) { message.error(error?.message || '创建导出任务失败'); }
  finally { submitting.value = false; }
}
</script>
<style scoped>
.audio-export-name { margin: 16px 0; }
.audio-export-name label { display: block; margin-bottom: 8px; }
.audio-export-help { color: #888; margin-top: 16px; }
html.dark-mode .audio-export-help { color: #aaa; }
</style>
