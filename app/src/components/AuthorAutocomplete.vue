<script setup lang="ts">
import { ref, watch, onBeforeUnmount, onDeactivated } from 'vue';
import axios, { CancelTokenSource } from 'axios';
import http from '@/store/http';

const props = withDefaults(defineProps<{
  value?: string | null;
  source?: 'videos' | 'audio' | 'follows';
  accountId?: string;
  placeholder?: string;
  allowClear?: boolean;
  borderless?: boolean;
}>(), { source: 'videos', placeholder: '输入作者名称', allowClear: true, borderless: false });
const emit = defineEmits<{
  (event: 'update:value', value: string): void;
  (event: 'pressEnter', value: KeyboardEvent): void;
}>();
const options = ref<{ value: string; label: string }[]>([]);
const input = ref<{ focus: () => void }>();
let timer: ReturnType<typeof setTimeout> | undefined;
let request: CancelTokenSource | undefined;
let revision = 0;

function cancelSearch() {
  revision++;
  if (timer) clearTimeout(timer);
  request?.cancel();
}
function scheduleSearch() {
  cancelSearch();
  options.value = [];
  const current = revision;
  const keyword = (props.value || '').trim();
  timer = setTimeout(async () => {
    request = axios.CancelToken.source();
    try {
      const result = await http.request<any, { code: number; data: string[] }>('/api/authors/suggestions', 'get',
        { keyword, source: props.source, accountId: props.accountId || undefined },
        { silent: true, cancelToken: request.token } as any);
      if (current !== revision) return;
      options.value = result.code === 0 && Array.isArray(result.data)
        ? [...new Set(result.data)].map(name => ({ value: name, label: name })) : [];
    } catch { if (current === revision) options.value = []; }
  }, 300);
}
watch(() => [props.value, props.source, props.accountId], () => {
  if ((props.value || '').trim()) scheduleSearch();
  else { cancelSearch(); options.value = []; }
});
onBeforeUnmount(cancelSearch);
onDeactivated(cancelSearch);
defineExpose({ focus: () => input.value?.focus() });
</script>

<template>
  <a-auto-complete :value="value || ''" :options="options" :filter-option="false" class="author-autocomplete" :class="{ 'is-plain': borderless }" @update:value="(text) => emit('update:value', text)">
    <a-input ref="input" :placeholder="placeholder" :allow-clear="allowClear" :bordered="!borderless" autocomplete="off" @focus="scheduleSearch" @pressEnter="(event) => emit('pressEnter', event)" />
  </a-auto-complete>
</template>

<style scoped>
.author-autocomplete { min-width: 0; width: 100%; }
.author-autocomplete.is-plain { flex: 1; color: inherit; }
.is-plain :deep(.ant-input-affix-wrapper) { padding: 0; background: transparent; color: inherit; }
.is-plain :deep(.ant-input) { background: transparent; color: inherit; font: inherit; }
</style>
