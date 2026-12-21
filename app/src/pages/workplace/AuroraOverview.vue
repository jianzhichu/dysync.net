<script setup lang="ts">
import { computed } from 'vue';
import { PlaySquareOutlined, DatabaseOutlined } from '@ant-design/icons-vue';

const props = defineProps<{
  total: number;
  size: string;
  categories: { name: string; color: string; size: string }[];
}>();

const distribution = computed(() => {
  const items = props.categories.filter(item => Number(item.size) > 0);
  const sum = items.reduce((n, item) => n + Number(item.size), 0);
  return items.map(item => ({ ...item, percent: Number(item.size) / sum * 100 }));
});
</script>

<template>
  <section class="overview">
    <div class="metric">
      <PlaySquareOutlined />
      <div>视频总数<strong>{{ total.toLocaleString() }}</strong></div>
    </div>
    <div class="metric">
      <DatabaseOutlined />
      <div>作品文件大小<strong>{{ size }} <small>GiB</small></strong></div>
    </div>
    <div class="distribution">
      存储分布
      <template v-if="distribution.length">
        <div class="bar">
          <span v-for="item in distribution" :key="item.name"
            :style="{ width: item.percent + '%', background: item.color }"></span>
        </div>
        <div class="legend">
          <span v-for="item in distribution" :key="item.name">
            <i :style="{ background: item.color }"></i>{{ item.name }} {{ item.percent < 0.1 ? '<0.1' : +item.percent.toFixed(1) }}%
          </span>
        </div>
      </template>
      <div v-else>暂无存储数据</div>
    </div>
  </section>
</template>

<style scoped>
.overview { display:grid; grid-template-columns:1fr 1.2fr 2.4fr; align-items:center; gap:20px;
  background:var(--dy-card); border:1px solid var(--dy-border); border-radius:16px; padding:22px; margin-bottom:16px; }
.metric { display:flex; align-items:center; gap:14px; color:var(--dy-muted); }
.metric .anticon { color:var(--dy-accent); background:var(--dy-tint); padding:14px; border-radius:14px; font-size:24px; }
.metric:nth-child(2) .anticon { color:#318bef; background:#318bef15; }
strong { display:block; font-size:clamp(22px,2.2vw,36px); color:var(--dy-text); line-height:1.35; }
small { font-size:14px; }
.bar { display:flex; border-radius:10px; overflow:hidden; height:16px; margin:10px 0; }
.legend { display:flex; flex-wrap:wrap; gap:4px 14px; color:var(--dy-muted); font-size:12px; }
i { display:inline-block; width:8px; height:8px; border-radius:50%; margin-right:5px; }
@container (max-width: 920px) {
  .overview { grid-template-columns:1fr 1.3fr; padding:14px; gap:12px; }
  .distribution { grid-column:1/-1; }
}
@container (max-width: 520px) {
  .metric .anticon { display:none; }
  strong { font-size:18px; }
}
</style>
