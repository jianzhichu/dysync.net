<template>
  <a-modal v-if="!direct" :visible="true" centered :footer="null" :width="1280"
    :style="{ maxWidth: '94vw', paddingBottom: 0 }" transition-name="" mask-transition-name=""
    :body-style="{ padding: 0, borderRadius: '14px', overflow: 'hidden' }"
    :closable="false" :keyboard="!busy && !active" :mask-closable="!busy && !active" @cancel="emit('close', changed)">
    <main class="my-douyin standalone profile-view">
      <header class="md-profile">
        <button type="button" class="md-profile-back" aria-label="关闭作者作品" :disabled="busy" @click="emit('close', changed)">
          <CloseOutlined />
        </button>
        <div class="md-profile-avatar">
          <img v-if="author.icon && !avatarFailed" :src="author.icon" :alt="author.name" @error="avatarFailed = true" />
          <span v-else>{{ author.name.slice(0, 1) }}</span>
        </div>
        <div class="md-profile-main">
          <h1>{{ author.name }}</h1>
          <p class="md-profile-stats">
            <span><strong>{{ loading ? author.count : videos.length }}</strong> 个本地视频</span>
            <span v-if="douyinNo">抖音号 {{ douyinNo }}</span>
          </p>
        </div>
        <button type="button" class="md-profile-shuffle" :disabled="!selected.size || loading || busy || failed"
          @click="confirmDelete([...selected])">
          <DeleteOutlined /> 批量永久删除
        </button>
      </header>

      <div class="md-profile-toolbar">
        <nav class="md-types" aria-label="视频分类">
          <button v-for="tab in typeTabs" :key="tab.label" type="button" class="md-type"
            :class="{ active: category === tab.label }" @click="category = tab.label">
            {{ tab.label }} <span>{{ tab.count }}</span>
          </button>
        </nav>
        <div class="md-profile-toolbar-side">
          <div class="md-orders" role="group" aria-label="排序方式">
            <button v-for="item in orders" :key="item.key" type="button" class="md-order"
              :class="{ active: order === item.key }" @click="order = item.key">{{ item.label }}</button>
          </div>
          <label class="md-search">
            <SearchOutlined />
            <input v-model.trim="keyword" type="search" placeholder="搜索这位博主的视频" autocomplete="off" />
          </label>
        </div>
      </div>

      <div class="selection">
        <a-checkbox :checked="allSelected" :indeterminate="!!selected.size && !allSelected"
          :disabled="loading || failed || busy || !items.length" @change="toggleAll">全选当前结果</a-checkbox>
        <span>已选 {{ selected.size }} / {{ items.length }}</span>
        <span v-if="loading">正在加载…</span>
        <button v-if="failed" class="md-type" @click="load">加载失败，重试</button>
        <button v-if="selected.size" class="md-type active" :disabled="busy" @click="confirmDelete([...selected])">
          <DeleteOutlined /> 永久删除（{{ selected.size }}）
        </button>
      </div>
      <section class="md-grid" aria-label="视频列表">
        <article v-for="video in items" :key="video.id" class="md-card" :class="{ picked: selected.has(video.id) }"
          @click="play(video)">
          <img v-if="!video.broken" :src="`/api/video/cover/${encodeURIComponent(video.id)}`" alt=""
            loading="lazy" @error="video.broken = true" />
          <div v-else class="md-card-placeholder"><PlayCircleOutlined /></div>
          <span class="md-card-badge">{{ video.viedoTypeStr }}</span>
          <div class="md-card-copy"><p>{{ video.videoTitle || '无标题' }}</p></div>
          <button class="play-cover" :aria-label="'播放 ' + (video.videoTitle || '无标题')" :disabled="busy" />
          <label class="pick" @click.stop>
            <input type="checkbox" :checked="selected.has(video.id)" :disabled="busy || loading || failed"
              :aria-label="'选择 ' + video.videoTitle" @change="toggle(video.id)" />
          </label>
        </article>
      </section>
      <div v-if="!loading && !failed && !items.length" class="md-state">暂无匹配的视频</div>
    </main>
  </a-modal>

  <a-modal v-if="active || direct" :visible="true" centered :width="900" :style="{ maxWidth: '85vw' }"
    :body-style="{ padding: 0 }" :closable="!busy" :keyboard="!busy" :mask-closable="!busy" @cancel="closePlayer">
    <template #title>
      <div class="player-title" :title="active?.videoTitle">{{ active?.videoTitle || author.name }}</div>
    </template>
    <div class="player">
      <a-spin v-if="!active" />
      <video v-else-if="!playError" :key="active.id" :src="`/api/video/play/${encodeURIComponent(active.id)}`"
        controls autoplay playsinline @error="playError = true" />
      <span v-else>视频无法播放，文件可能已移除</span>
    </div>
    <template #footer>
      <div class="player-actions">
        <a-button shape="circle" title="上一条" aria-label="上一条" :disabled="busy || index <= 0" @click="play(items[index - 1])">
          <LeftOutlined />
        </a-button>
        <span>{{ index + 1 }} / {{ items.length }}</span>
        <a-button shape="circle" title="下一条" aria-label="下一条" :disabled="busy || index < 0 || index >= items.length - 1"
          @click="play(items[index + 1])"><RightOutlined /></a-button>
        <a-button danger type="primary" :disabled="loading || !active" :loading="busy"
          @click="active && confirmDelete([active.id])">永久删除</a-button>
      </div>
    </template>
  </a-modal>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { CloseOutlined, DeleteOutlined, LeftOutlined, RightOutlined, SearchOutlined, PlayCircleOutlined } from '@ant-design/icons-vue';
import { Modal, message } from 'ant-design-vue';
import { useApiStore } from '@/store';

interface Video {
  id: string;
  authorId?: string;
  videoTitle?: string;
  broken?: boolean;
  viedoTypeStr: string;
  syncTime?: string;
  createTime?: string;
}

const props = defineProps<{ author: { name: string; icon: string; count: number; uperId?: string } }>();
const emit = defineEmits<{ (event: 'close', changed: boolean): void }>();
const api = useApiStore();
const videos = ref<Video[]>([]);
const active = ref<Video>();
const playError = ref(false);
const loading = ref(true);
const failed = ref(false);
const busy = ref(false);
const selected = ref(new Set<string>());
const direct = ref(props.author.count <= 4);
const avatarFailed = ref(false);
const douyinNo = ref('');
const category = ref('全部');
const keyword = ref('');
const orders = [
  { key: 'syncTime', label: '最新同步' },
  { key: 'createTime', label: '最新发布' },
] as const;
const order = ref<'syncTime' | 'createTime'>('syncTime');
const typeTabs = computed(() => {
  const counts = new Map<string, number>();
  for (const video of videos.value) {
    counts.set(video.viedoTypeStr, (counts.get(video.viedoTypeStr) || 0) + 1);
  }
  return [{ label: '全部', count: videos.value.length },
    ...Array.from(counts, ([label, count]) => ({ label, count }))];
});
const items = computed(() => {
  const search = keyword.value.toLowerCase();
  const key = order.value;
  return videos.value.filter(video =>
    (category.value === '全部' || category.value === video.viedoTypeStr) &&
    (!search || video.videoTitle?.toLowerCase().includes(search))
  ).sort((a, b) => (b[key] || '').localeCompare(a[key] || ''));
});
const index = computed(() => items.value.findIndex(video => video.id === active.value?.id));
const allSelected = computed(() => items.value.length > 0 && selected.value.size === items.value.length);
watch([category, keyword], () => selected.value.clear());

function play(video: Video) {
  if (busy.value || !video) return;
  playError.value = false;
  active.value = video;
}

function closePlayer() {
  active.value = undefined;
  if (direct.value) emit('close', changed);
}

async function loadProfile() {
  try {
    const res = await api.AuthorVideoProfile(props.author.uperId || '', props.author.name);
    if (res.code === 0) douyinNo.value = res.data?.douyinNo || '';
  } catch {
    // 作者资料不可用时仍可浏览本地视频。
  }
}
let changed = false;
let closed = false;

function toggle(id: string) {
  if (!selected.value.delete(id)) selected.value.add(id);
}

function toggleAll() {
  selected.value = new Set(allSelected.value ? [] : items.value.map(video => video.id));
}

async function load() {
  loading.value = true;
  failed.value = false;
  const { uperId, name } = props.author;
  const seen = new Set<string>();
  videos.value = [];
  selected.value.clear();
  try {
    for (let page = 1; !closed; page++) {
      const res = await api.AuthorVideoPageList(page, 100, uperId || '', name);
      if (closed) return;
      if (res.code !== 0 || !res.data) throw new Error(res.message);
      const rows: Video[] = res.data.data ?? [];
      for (const video of rows) {
        // 按名称查询时，排除同名但有独立作者 ID 的视频。
        if (!video.id || seen.has(video.id) || (!uperId && video.authorId?.trim())) continue;
        video.viedoTypeStr = video.viedoTypeStr?.replace(/^我[的]?/, '').replace(/的$/, '') || '其他';
        seen.add(video.id);
        videos.value.push(video);
      }
      if (res.data.total > 4) direct.value = false;
      if (!rows.length || page * 100 >= res.data.total) break;
    }
    if (closed) return;
    category.value = '全部';
    keyword.value = '';
    direct.value = !changed && videos.value.length > 0 && videos.value.length <= 4;
    if (direct.value) play(items.value[0]);
    else loadProfile();
  } catch {
    direct.value = false;
    failed.value = true;
  } finally {
    loading.value = false;
  }
}

function confirmDelete(ids: string[]) {
  if (!ids.length || busy.value || loading.value) return;
  Modal.confirm({
    title: active.value ? '永久删除正在播放的视频？' : `永久删除选中的 ${ids.length} 个视频？`,
    content: '视频文件将被删除，后续同步也不会再下载。此操作无法撤销。',
    okText: '永久删除',
    okType: 'danger',
    cancelText: '取消',
    maskClosable: false,
    keyboard: false,
    async onOk() {
      busy.value = true;
      changed = true;
      const previousIndex = index.value;
      let done = 0;
      try {
        // 超过 30 条时服务端只返回任务提交状态，分批等待实际删除结果。
        while (done < ids.length) {
          const batch = ids.slice(done, done + 30);
          const res = await api.BathRealDelete({ ids: batch });
          if (res.code !== 0 || !res.data) throw new Error(res.message);
          const removed = new Set(batch);
          videos.value = videos.value.filter(video => !removed.has(video.id));
          batch.forEach(id => selected.value.delete(id));
          done += batch.length;
        }
        if (!typeTabs.value.some(tab => tab.label === category.value)) category.value = '全部';
        active.value = undefined;
        if (direct.value) {
          playError.value = false;
          if (items.value.length) active.value = items.value[Math.min(previousIndex, items.value.length - 1)];
          else emit('close', true);
        }
        message.success(`已永久删除 ${done} 个视频`);
      } catch {
        message.error(`已确认删除 ${done} 个视频，其余删除结果请核对列表`);
        active.value = undefined;
        await load();
      } finally {
        busy.value = false;
      }
    },
  });
}

onMounted(load);
onUnmounted(() => { closed = true; });
</script>

<style scoped lang="less">
@import "../feed/feed.less";
</style>
<style scoped>
.my-douyin.standalone.profile-view {
  box-sizing: border-box;
  height: 86vh;
  height: 86dvh;
  overflow-y: auto;
  overscroll-behavior: contain;
}
.selection {
  position: sticky;
  z-index: 2;
  top: 0;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
  max-width: 1600px;
  margin: -10px auto 12px;
  padding: 10px 0;
  background: #101b2bef;
  color: #bfcee1;
  font-size: 13px;
}
.selection :deep(.ant-checkbox-wrapper) { color: inherit; }
.selection .md-type { margin-left: auto; padding: 4px 12px; }
.md-card.picked { outline: 3px solid #639eff; }
.play-cover { position: absolute; inset: 0; background: transparent; border: 0; cursor: pointer; }
.play-cover:focus-visible { outline: 3px solid white; outline-offset: -4px; }
.pick { position: absolute; top: 6px; left: 6px; display: flex; padding: 6px; border-radius: 7px; background: #10152899; cursor: pointer; }
.pick input { width: 17px; height: 17px; cursor: pointer; accent-color: #387df1; }
.player-title { margin-right: 32px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
.player { display: grid; grid-template: minmax(0, 1fr) / minmax(0, 1fr); place-items: center; height: min(420px, 60vh); background: black; color: white; }
.player video { width: 100%; height: 100%; min-height: 0; min-width: 0; object-fit: contain; }
.player-actions { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
.player-actions .ant-btn-dangerous { margin-left: auto; }
@media (max-width: 768px) {
  .player { height: min(300px, 60vh); }
  .player-actions { gap: 6px; }
}
</style>
