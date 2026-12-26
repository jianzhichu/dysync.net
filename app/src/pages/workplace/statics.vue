<template>
  <div class="stats-dashboard" :class="{ modern: aurora }">
    <div class="dashboard-container">
      <AuroraOverview v-if="aurora" :total="totalVideos" :size="fileSizeTotal" :categories="categories" />
      <section class="stats-overview">
        <div v-if="aurora" class="chart-card secondary-card main-card stats-right">
          <TagBubbleChart v-model:days="bubbleDays" :data="bubbleData" :status="bubbleStatus" />
          <a-button type="text" shape="circle" class="fullscreen-btn" aria-label="放大气泡图" @click="openFullChart(true)">
            <FullscreenOutlined />
          </a-button>
        </div>
        <div class="chart-card secondary-card main-card stats-right">
          <strong v-if="aurora" class="trend-title">近30天 · 同步趋势</strong>
          <div v-show="showTrend" class="chart-container" ref="chartRef"></div>
          <TagBubbleChart v-model:days="bubbleDays" v-if="!showTrend" :data="bubbleData" :status="bubbleStatus" />
          <a-button v-if="!aurora" type="text" shape="circle" class="fullscreen-btn switch-chart"
            :title="switchTitle" :aria-label="switchTitle" @click="bubbleMode = !bubbleMode">
            <LineChartOutlined v-if="bubbleMode" />
            <DotChartOutlined v-else />
          </a-button>
          <a-button type="text" shape="circle" class="fullscreen-btn" :aria-label="showTrend ? '放大趋势图' : '放大气泡图'"
            @click="openFullChart(!showTrend)">
            <FullscreenOutlined />
          </a-button>
        </div>

        <div v-if="!aurora" class="stat-card primary-card main-card stats-left">
          <div class="stat-header">
            <div class="main-stat-item total-videos-item">
              <span class="stat-meta">视频总数</span>
              <div class="stat-value">{{ totalVideos }}</div>
            </div>
            <div class="main-stat-item total-space-item">
              <span class="stat-meta" title="实际落盘的作品文件大小，单位 GiB">作品文件大小</span>
              <div class="stat-value">{{ fileSizeTotal }} <span class="unit">GiB</span></div>
            </div>
          </div>

          <div class="stat-subitems">
            <div class="subitem" :title="`我喜欢的视频数: ${favoriteCount} | 占用空间: ${favoriteSize}G`">
              <div class="subitem-icon like-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M20.84 4.61a5.5 5.5 0 0 0-7.78 0L12 5.67l-1.06-1.06a5.5 5.5 0 0 0-7.78 7.78l1.06 1.06L12 21.23l7.78-7.78 1.06-1.06a5.5 5.5 0 0 0 0-7.78z"></path>
                </svg>
              </div>
              <span class="subitem-meta">我喜欢的</span>
              <span class="subitem-value">
                {{ favoriteCount }}<span class="split" v-if="favoriteCount>0">/{{ favoriteSize }}G</span>
              </span>
            </div>
            <div class="subitem" :title="`我收藏的视频数: ${collectCount} | 占用空间: ${collectSize}G`">
              <div class="subitem-icon collect-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z"></path>
                </svg>
              </div>
              <span class="subitem-meta">我收藏的</span>
              <span class="subitem-value">
                {{ collectCount }}<span class="split" v-if="collectCount>0">/{{ collectSize }}G</span>
              </span>
            </div>
            <div class="subitem" :title="`我关注的视频数: ${followCount} | 占用空间: ${followSize}G`">
              <div class="subitem-icon follow-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M16 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"></path>
                  <circle cx="8.5" cy="7" r="4"></circle>
                  <line x1="20" y1="8" x2="20" y2="14"></line>
                  <line x1="23" y1="11" x2="17" y2="11"></line>
                </svg>
              </div>
              <span class="subitem-meta">我关注的</span>
              <span class="subitem-value">
                {{ followCount }}<span class="split" v-if="followCount>0">/{{ followSize }}G</span>
              </span>
            </div>
            <div class="subitem" :title="`图文视频数: ${graphicVideoCount} | 占用空间: ${graphicVideoSize}G`">
              <div class="subitem-icon graphic-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <rect x="3" y="3" width="18" height="18" rx="2" ry="2"></rect>
                  <circle cx="8.5" cy="8.5" r="1.5"></circle>
                  <polyline points="21 15 16 10 5 21"></polyline>
                </svg>
              </div>
              <span class="subitem-meta">图文视频</span>
              <span class="subitem-value">
                {{ graphicVideoCount }}<span class="split" v-if="graphicVideoCount>0">/{{ graphicVideoSize }}G</span>
              </span>
            </div>
            <div class="subitem" :title="`合集数量: ${mixCount} | 占用空间: ${videoMixSize}G`">
              <div class="subitem-icon mix-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <rect x="3" y="4" width="18" height="18" rx="2" ry="2"></rect>
                  <line x1="16" y1="2" x2="16" y2="6"></line>
                  <line x1="8" y1="2" x2="8" y2="6"></line>
                  <line x1="3" y1="10" x2="21" y2="10"></line>
                </svg>
              </div>
              <span class="subitem-meta">合集</span>
              <span class="subitem-value">
                {{ mixCount }}<span class="split" v-if="mixCount>0">/{{ videoMixSize }}G</span>
              </span>
            </div>
            <div class="subitem" :title="`合集数量: ${seriesCount} | 占用空间: ${videoSeriesSize}G`">
              <div class="subitem-icon series-icon">
                <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
                  <path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"></path>
                  <polyline points="3.27 6.96 12 12.01 20.73 6.96"></polyline>
                  <line x1="12" y1="22.08" x2="12" y2="12"></line>
                </svg>
              </div>
              <span class="subitem-meta">短剧</span>
              <span class="subitem-value">
                {{ seriesCount }}<span class="split" v-if="seriesCount>0">/{{ videoSeriesSize }}G</span>
              </span>
            </div>
          </div>
        </div>

      </section>

      <!-- 视频作者统计 -->
      <section class="detailed-stats">
        <div class="stats-header">
          <h2 class="section-title">视频作者（{{ totalAuthors.toLocaleString() }}）</h2>
          <a-button type="text" shape="circle" @click="toggleOrder" :title="sortLabel" :aria-label="sortLabel">
            <template #icon>
              <SortDescendingOutlined v-if="descending" />
              <SortAscendingOutlined v-else />
            </template>
          </a-button>
        </div>

        <div class="stats-content">
          <div class="authors-grid">
            <div class="author-card" v-for="(author, index) in authors" :key="authorKey(author)"
              :class="{ visited: visitedAuthors.has(authorKey(author)) }" @click="openGallery(author)">
              <span v-if="aurora" class="rank">{{ String(index + 1).padStart(2, '0') }}</span>
              <div class="author-info-row">
                <div class="author-avatar author-open-link" role="link" tabindex="0" @click.stop="openAuthorFeed(author)" @dblclick.stop @keydown.enter.stop="openAuthorFeed(author)">
                  <img :src="author.icon" alt="作者头像" />
                </div>
                <div class="author-info">
                  <h3 class="author-name author-open-link" role="button" tabindex="0" title="单击查看视频，双击删除该作者所有视频"
                    @click.stop="onAuthorNameClick(author, $event)" @keydown.enter.stop="openGallery(author)"
                    @keydown.space.prevent.stop="openGallery(author)" @keydown.delete.stop="handleDeleteItem(author)">{{ author.name }}</h3>
                  <p v-if="!aurora" class="author-stats">同步数量: {{ author.count }}</p>
                </div>
              </div>
              <button type="button" class="author-gallery"
                :aria-label="`查看${author.name}的 ${author.count} 个视频`" title="查看视频海报墙">
                <span class="author-progress">
                  <span class="progress-bar" :style="{ width: `${author.count / (aurora ? maxCount : (totalVideos || 1)) * 100}%` }"></span>
                </span>
                <b v-if="aurora">{{ author.count }}</b>
              </button>
            </div>
          </div>
          <div ref="authorLoadMoreRef" class="author-load-more">
            <a-spin v-if="authorLoading" size="small" />
            <a-button v-else-if="authorHasMore" type="link" @click="loadAuthors()">加载更多作者</a-button>
            <span v-else-if="authors.length">已加载全部 {{ totalAuthors }} 位作者</span>
            <span v-else>暂无作者数据</span>
          </div>
        </div>
      </section>
    </div>

    <AuthorGallery v-if="galleryAuthor" :author="galleryAuthor" @close="closeGallery" />

    <a-modal v-model:visible="showStatisticsSetup" title="需要初始化视频统计"
      ok-text="前往系统配置" cancel-text="稍后"
      @ok="openStatisticsSetup">
      <p>全量分类统计尚未完成，请前往系统配置，点击“重建视频统计”。</p>
      <p>重建期间会暂停调度任务，完成后自动恢复原调度状态。</p>
    </a-modal>

    <!-- 新增：全屏图表模态窗口 -->
    <a-modal v-model:visible="showFullChartModal" :title="bubbleMode ? '分类同步气泡图' : '近30天同步曲线图'" width="80%" destroyOnClose @resize="handleFullChartResize" @cancel="destroyFullChart">
      <div class="expanded-chart">
        <TagBubbleChart v-model:days="bubbleDays" v-if="bubbleMode" :data="bubbleData" :status="bubbleStatus" expanded />
        <div v-else class="full-chart-container" ref="fullChartRef"></div>
        <a-button type="text" shape="circle" class="fullscreen-btn switch-chart"
          :title="switchTitle" :aria-label="switchTitle" @click="bubbleMode = !bubbleMode">
          <LineChartOutlined v-if="bubbleMode" />
          <DotChartOutlined v-else />
        </a-button>
      </div>
    </a-modal>
  </div>
</template>

<script lang="ts" setup>
import { computed, ref, onMounted, onUnmounted, watch, nextTick } from 'vue';
import { useApiStore } from '@/store';
import http from '@/store/http';
import { useRouter } from 'vue-router';
import { message, Modal } from 'ant-design-vue';
import * as echarts from 'echarts';
import { SortAscendingOutlined, SortDescendingOutlined, FullscreenOutlined, DotChartOutlined, LineChartOutlined } from '@ant-design/icons-vue';
import { aurora, dark } from '@/theme/appearance';
import AuthorGallery from './AuthorGallery.vue';
import AuroraOverview from './AuroraOverview.vue';
import TagBubbleChart from './TagBubbleChart.vue';

const bubbleDays = ref(0);
const bubbleMode = ref(true);
const showTrend = computed(() => aurora.value || !bubbleMode.value);
const bubbleData = ref<{ name: string; count: number; bytes: number }[]>();
const bubbleStatus = ref('');
watch([() => aurora.value || bubbleMode.value, bubbleDays], async ([active, days], _, onCleanup) => {
  if (!active) return;
  let stale = false;
  onCleanup(() => { stale = true; });
  bubbleStatus.value = '加载中…';
  try {
    const res = await useApiStore().VideoTagBubbles(days);
    if (stale) return;
    if (res.code !== 0) throw new Error(res.message);
    bubbleData.value = res.data;
    bubbleStatus.value = res.data.length ? '' : '该时段暂无带标签的同步记录';
  } catch (error) {
    if (!stale) bubbleStatus.value = error instanceof Error ? error.message : '加载失败，请刷新页面重试';
  }
}, { immediate: true });
const switchTitle = computed(() => bubbleMode.value ? '切换到同步折线图' : '切换到分类气泡图');

// 类型接口不变
interface Author {
  name: string;
  count: number;
  icon: string;
  uperId?: string;
}
interface SyncDataItem {
  date: string;
  favorite: number;
  collect: number;
  follow: number;
  graphic: number;
  mix: number;
  series: number;
}

// 状态管理 - 保留所有原有变量
const totalVideos = ref<number>(0);
const totalAuthors = ref<number>(0);
const fileSizeTotal = ref<string>('0.00');
const totalDiskSize = ref<string>('0.00');

const favoriteCount = ref<number>(0);
const collectCount = ref<number>(0);
const followCount = ref<number>(0);
const graphicVideoCount = ref<number>(0);
const mixCount = ref<number>(0);
const seriesCount = ref<number>(0);

const favoriteSize = ref<string>('0.00');
const collectSize = ref<string>('0.00');
const followSize = ref<string>('0.00');
const graphicVideoSize = ref<string>('0.00');
const videoMixSize = ref<string>('0.00');
const videoSeriesSize = ref<string>('0.00');

const categories = computed(() => [
  { name: '我收藏的', count: collectCount.value, size: collectSize.value, color: '#635aff' },
  { name: '我关注的', count: followCount.value, size: followSize.value, color: '#20c6bc' },
  { name: '图文视频', count: graphicVideoCount.value, size: graphicVideoSize.value, color: '#ff8266' },
  { name: '我喜欢的', count: favoriteCount.value, size: favoriteSize.value, color: '#f66ba2' },
  { name: '合集', count: mixCount.value, size: videoMixSize.value, color: '#ffb64c' },
  { name: '短剧', count: seriesCount.value, size: videoSeriesSize.value, color: '#45aff5' },
]);

const galleryAuthor = ref<Author>();
const visitedAuthors = ref(new Set<string>());
const authorKey = (author: Author) => author.uperId ? `id:${author.uperId}` : `name:${author.name}`;
let nameClickTimer: number | undefined;

function openGallery(author: Author) {
  window.clearTimeout(nameClickTimer);
  visitedAuthors.value.add(authorKey(author));
  galleryAuthor.value = author;
}

function onAuthorNameClick(author: Author, event: MouseEvent) {
  // 仅作者名需要区分单击查看与双击删除。
  window.clearTimeout(nameClickTimer);
  if (event.detail === 2) {
    handleDeleteItem(author);
  } else if (event.detail === 1) {
    nameClickTimer = window.setTimeout(() => openGallery(author), 300);
  }
}
const descending = ref(true);
const sortLabel = computed(() => descending.value ? '视频数量降序，点击切换为升序' : '视频数量升序，点击切换为降序');
let authorRequest = 0;

function toggleOrder() {
  descending.value = !descending.value;
  loadAuthors(true);
}

function closeGallery(changed: boolean) {
  galleryAuthor.value = undefined;
  if (changed) {
    loadDashboardData();
    loadAuthors(true);
  }
}

const authors = ref<Author[]>([]);
const maxCount = ref(1);
const router = useRouter();
const showStatisticsSetup = ref(false);
let dashboardDisposed = false;
async function checkStatisticsSetup() {
  try {
    const result: any = await http.request('/api/video/statistics/status', 'get');
    if (!dashboardDisposed && result.code === 0 && result.data?.ready === false)
      showStatisticsSetup.value = true;
  } catch (error) {
    console.warn('检查视频统计状态失败', error);
  }
}
function openStatisticsSetup() {
  showStatisticsSetup.value = false;
  router.push('/set');
}
const AUTHOR_PAGE_SIZE = 30;
const authorPageIndex = ref(0);
const authorLoading = ref(false);
const authorHasMore = ref(true);
const authorLoadMoreRef = ref<HTMLDivElement | null>(null);
let authorObserver: IntersectionObserver | null = null;

const chartRef = ref<HTMLDivElement | null>(null);
let chartInstance: echarts.ECharts | null = null;
const syncData = ref<SyncDataItem[]>([]);
const CHART_DAYS = 30;

// 新增：全屏图表相关变量
const showFullChartModal = ref<boolean>(false); // 控制模态窗口显示
const fullChartRef = ref<HTMLDivElement | null>(null); // 全屏图表容器
let fullChartInstance: echarts.ECharts | null = null; // 全屏图表实例

defineOptions({
  name: 'StatsDashboard',
});

//获取chart数据
const generateSyncData = () => {
  useApiStore()
    .VideoChart(CHART_DAYS)
    .then((res) => {
      if (res.code === 0) {
        syncData.value = res.data;
        initChart();
      }
    })
    .catch((r) => {
      console.log(r);
    });
};

// 原有方法：初始化普通图表（提取公共配置，方便复用）
const colors = ['#5470c6', '#91cc75', '#fac858', '#ee6666', '#73c0de', '#3ba272'];
const trendNames = ['我喜欢的', '我收藏的', '我关注的', '图文视频', '合集', '短剧'];

function createTrendChart(el: HTMLDivElement) {
  const chart = echarts.init(el, undefined, { renderer: 'svg' });
  const lights = colors.map((color, i) => {
    const light = document.createElement('span');
    light.className = 'trend-light';
    light.style.color = color;
    light.style.animationDelay = `-${i * 8 / colors.length}s`;
    return light;
  });
  chart.on('legendselectchanged', (event) => {
    const { selected } = event as { selected: Record<string, boolean> };
    lights.forEach((light, i) => { light.hidden = !selected[trendNames[i]]; });
  });
  const paths: string[] = [];
  chart.on('finished', () => {
    const svg = el.querySelector('svg');
    if (!svg) return;
    lights.forEach((light, i) => {
      const path = svg.querySelector(`path[fill="none"][stroke="${colors[i]}"][d*="C"]`);
      const d = path?.getAttribute('d');
      // 悬停高亮可能临时改变 SVG 描边，沿用上次的路径即可继续播放。
      if (!d) return;
      if (paths[i] !== d) {
        paths[i] = d;
        light.style.offsetPath = `path("${d}")`;
      }
      if (!light.parentNode) svg.parentElement?.appendChild(light);
    });
  });
  return chart;
}

const getChartOption = (data: SyncDataItem[]): echarts.EChartsOption => {
  const dateList = data.map((item) => item.date);

  return {
    animation: true,
    animationDuration: 1500,
    animationEasing: 'linear',
    animationDurationUpdate: 350,
    animationEasingUpdate: 'cubicOut',
    backgroundColor: 'transparent',
    tooltip: {
      trigger: 'axis',
      zlevel: 100,
      appendToBody: true,
      confine: false,
      axisPointer: { type: 'cross' },
      backgroundColor: 'rgba(0,0,0,0.6)',
      textStyle: { fontSize: 12, color: '#fff' },
      padding: [8, 12],
      className: 'custom-chart-tooltip',
    },
    legend: {
      type: 'scroll',
      data: trendNames,
      top: 0,
      textStyle: {
        color: document.documentElement.classList.contains('dark-mode') ? '#eaeaea' : '#333',
      },
    },
    grid: {
      left: '3%',
      right: '4%',
      bottom: '3%',
      top: 54,
      containLabel: true,
    },
    xAxis: [
      {
        type: 'category',
        data: dateList,
        axisTick: { alignWithLabel: true },
        axisLine: {
          lineStyle: { color: document.documentElement.classList.contains('dark-mode') ? '#444' : '#ccc' },
        },
        axisLabel: {
          color: document.documentElement.classList.contains('dark-mode') ? '#b0b0c3' : '#666',
          fontSize: 11,
        },
      },
    ],
    yAxis: [
      {
        type: 'value',
        name: '同步数量',
        nameTextStyle: { color: document.documentElement.classList.contains('dark-mode') ? '#eaeaea' : '#333' },
        axisLine: { lineStyle: { color: document.documentElement.classList.contains('dark-mode') ? '#444' : '#ccc' } },
        axisLabel: { color: document.documentElement.classList.contains('dark-mode') ? '#b0b0c3' : '#666' },
        splitLine: {
          lineStyle: {
            color: document.documentElement.classList.contains('dark-mode')
              ? 'rgba(255,255,255,0.1)'
              : 'rgba(0,0,0,0.05)',
          },
        },
      },
    ],
    series: [
      {
        name: '我喜欢的',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[0] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: {
          focus: 'series',
          symbolSize: 6,
        } as any,
        data: data.map((item) => item.favorite),
      },
      {
        name: '我收藏的',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[1] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: { focus: 'series', symbolSize: 6 },
        data: data.map((item) => item.collect),
      },
      {
        name: '我关注的',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[2] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: { focus: 'series', symbolSize: 6 },
        data: data.map((item) => item.follow),
      },
      {
        name: '图文视频',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[3] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: { focus: 'series', symbolSize: 6 },
        data: data.map((item) => item.graphic),
      },
      {
        name: '合集',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[4] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: { focus: 'series', symbolSize: 6 },
        data: data.map((item) => item.mix),
      },
      {
        name: '短剧',
        type: 'line',
        stack: 'Total',
        smooth: true,
        lineStyle: { width: 2, color: colors[5] },
        showSymbol: true,
        symbol: 'circle',
        symbolSize: 4,
        emphasis: { focus: 'series', symbolSize: 6 },
        data: data.map((item) => item.series),
      },
    ],
  };
};

// 原有方法：初始化普通图表
const initChart = () => {
  if (!chartRef.value || !showTrend.value) return;
  if (chartInstance) chartInstance.dispose();

  chartInstance = createTrendChart(chartRef.value);
  const option = getChartOption(syncData.value);
  chartInstance.setOption(option);

};

watch(dark, () => {
  if (showTrend.value) {
    const option = getChartOption(syncData.value);
    chartInstance?.setOption(option);
    fullChartInstance?.setOption({ xAxis: option.xAxis, yAxis: option.yAxis, legend: option.legend });
  }
}, { flush: 'post' });

watch(showTrend, (visible) => {
  if (!visible) return;
  if (chartInstance) chartInstance.resize();
  else generateSyncData();
}, { flush: 'post' });

const chartObserver = new ResizeObserver(() => {
  if (showTrend.value) chartInstance?.resize();
});
// 新增：打开全屏图表窗口
const openFullChart = (bubble: boolean) => {
  bubbleMode.value = bubble;
  showFullChartModal.value = true;
};
const initFullChart = (el: HTMLDivElement) => {
  try {
    // 初始化全屏图表
    fullChartInstance = createTrendChart(el);
    const option = getChartOption(syncData.value);
    // 调整全屏图表的网格和字号，优化显示效果
    option.grid = {
      left: '4%',
      right: '4%',
      bottom: '5%',
      top: '8%',
      containLabel: true,
    };
    if (option.xAxis && Array.isArray(option.xAxis) && option.xAxis[0]) {
      option.xAxis[0].axisLabel = {
        ...option.xAxis[0].axisLabel,
        fontSize: 12,
      };
    }
    if (option.yAxis && Array.isArray(option.yAxis) && option.yAxis[0]) {
      option.yAxis[0].axisLabel = {
        ...option.yAxis[0].axisLabel,
        fontSize: 12,
      };
    }

    fullChartInstance.setOption(option);
  } catch (error) {
    console.error('全屏图表初始化失败：', error);
  }
};

// 新增：处理全屏图表窗口大小变化
const handleFullChartResize = () => {
  const chart = fullChartInstance;
  if (!chart) return;
  const el = chart.getDom();
  if (el.clientWidth !== chart.getWidth() || el.clientHeight !== chart.getHeight()) chart.resize();
};

// 新增：销毁全屏图表实例
const destroyFullChart = () => {
  fullChartInstance?.dispose();
  fullChartInstance = null;
};

watch([fullChartRef, showFullChartModal, syncData], ([el, open], _, cleanup) => {
  if (!el || !open || bubbleMode.value) return;
  initFullChart(el);
  const observer = new ResizeObserver(handleFullChartResize);
  observer.observe(el);
  cleanup(() => {
    observer.disconnect();
    destroyFullChart();
  });
}, { flush: 'post' });

onMounted(async () => {
  if (chartRef.value) chartObserver.observe(chartRef.value);
  if (showTrend.value) generateSyncData();
  await Promise.all([loadDashboardData(), loadAuthors(true), checkStatisticsSetup()]);
  await nextTick();
  authorObserver = new IntersectionObserver(
    (entries) => {
      if (entries[0]?.isIntersecting) loadAuthors();
    },
    { rootMargin: '240px 0px' }
  );
  if (authorLoadMoreRef.value) authorObserver.observe(authorLoadMoreRef.value);
});

// 新增：窗口关闭时销毁全屏图表
onUnmounted(() => {
  dashboardDisposed = true;
  window.clearTimeout(nameClickTimer);
  chartObserver.disconnect();
  chartInstance?.dispose();
  authorObserver?.disconnect();
  authorObserver = null;
  destroyFullChart();
});

async function loadAuthors(reset = false) {
  if (!reset && (authorLoading.value || !authorHasMore.value)) return;
  const request = ++authorRequest;
  if (reset) {
    authors.value = [];
    authorPageIndex.value = 0;
    authorHasMore.value = true;
  }

  const nextPage = reset ? 1 : authorPageIndex.value + 1;
  authorLoading.value = true;
  try {
    const res = await useApiStore().VideoAuthorStatics(nextPage, AUTHOR_PAGE_SIZE, descending.value);
    if (request !== authorRequest) return;
    if (res?.code !== 0 || !res?.data) {
      message.warning(res?.message || '获取视频作者失败');
      return;
    }

    const pageAuthors = (res.data.data ?? []) as Author[];
    maxCount.value = Math.max(1, Number(res.data.maxCount) || totalVideos.value || 1);
    authors.value = reset ? pageAuthors : [...authors.value, ...pageAuthors];
    authorPageIndex.value = nextPage;
    totalAuthors.value = res.data.total ?? authors.value.length;
    authorHasMore.value = authors.value.length < totalAuthors.value;
  } catch (err: any) {
    if (request !== authorRequest) return;
    console.error('加载视频作者失败：', err);
    message.error(err?.message || err?.msg || '加载视频作者失败');
  } finally {
    if (request === authorRequest) authorLoading.value = false;
  }
}

function openAuthorFeed(author: Author) {
  window.clearTimeout(nameClickTimer);
  visitedAuthors.value.add(authorKey(author));
  const href = router.resolve({
    path: '/me',
    query: {
      author: author.uperId || undefined,
      name: author.name,
    },
  }).href;
  window.open(href, '_blank', 'noopener,noreferrer');
}

const loadDashboardData = async () => {
  try {
    const res = await useApiStore().VideoStatics();

    // 🔴 核心修复：先校验返回结构，再读取数据
    if (res?.code !== 0 || !res?.data) {
      message.warning(res?.message || '获取仪表盘数据失败');
      return;
    }

    const data = res.data;

    // 使用可选链 + 默认值，逐个字段安全赋值
    totalVideos.value = data.videoCount ?? 0;
    fileSizeTotal.value = data.videoSizeTotal ?? '0.00';
    totalDiskSize.value = data.totalDiskSize ?? '0.00';

    favoriteCount.value = data.favoriteCount ?? 0;
    collectCount.value = data.collectCount ?? 0;
    followCount.value = data.followCount ?? 0;
    graphicVideoCount.value = data.graphicVideoCount ?? 0;
    mixCount.value = data.mixCount ?? 0;
    seriesCount.value = data.seriesCount ?? 0;

    favoriteSize.value = data.videoFavoriteSize ?? '0.00';
    collectSize.value = data.videoCollectSize ?? '0.00';
    followSize.value = data.videoFollowSize ?? '0.00';
    graphicVideoSize.value = data.graphicVideoSize ?? '0.00';
    videoMixSize.value = data.videoMixSize ?? '0.00';
    videoSeriesSize.value = data.videoSeriesSize ?? '0.00';
  } catch (err) {
    console.error('加载仪表盘数据失败：', err);
    message.error('加载仪表盘数据异常，请刷新重试');
  }
};

const handleDeleteItem = (item: Author) => {
  Modal.confirm({
    title: '确认删除',
    content: `确定要删除博主「${item.name}」所有视频吗？删除后将无法恢复。`,
    okText: '确认删除',
    cancelText: '取消',
    okType: 'danger',
    maskClosable: false,
    onOk: () =>
      new Promise((resolve, reject) => {
        useApiStore()
          .DeleteByAuthor(item.uperId!)
          .then((res) => {
            res.code === 0
              ? (message.success('操作已提交，可稍后去日志查看结果'), resolve(true))
              : (message.error('删除失败：' + (res.message || '未知错误')), reject(false));
          })
          .catch((err) => {
            console.error('删除博主视频异常', err);
            message.error('删除异常：' + err);
            reject(false);
          });
      }),
  });
};
</script>

<style scoped>
@supports (offset-path: path("M0 0L1 1")) {
    :deep(.trend-light) {
      position: absolute;
      top: 0;
      left: 0;
      width: 11px;
      height: 11px;
      border-radius: 50%;
      background: radial-gradient(circle, white 15%, currentColor 65%);
      box-shadow: 0 0 5px currentColor, 0 0 12px currentColor;
      pointer-events: none;
      animation: travel 8s linear infinite;
    }
}
@keyframes travel {
  0% { offset-distance: 0%; opacity: 0; }
  3%, 97% { opacity: 1; }
  100% { offset-distance: 100%; opacity: 0; }
}
/* 左侧图表约67%，右侧统计约33% */
.stats-overview {
  display: grid;
  grid-template-columns: minmax(0, 2fr) minmax(344px, 1fr);
  align-items: stretch;
  gap: 8px;
  margin-bottom: 20px;
}
.stats-left {
  container-type: inline-size;
  padding: 10px 25px !important; /* 复用原统计卡片的padding */
  min-width: 0;
  display: flex;
  flex-direction: column;
}
.stats-right {
  padding: 10px 20px; /* 复用原图表卡片的padding */
  min-width: 0;
  min-height: clamp(310px, 36vh, 400px);
  display: flex;
  flex-direction: column;
  position: relative; /* 新增：为全屏按钮提供定位容器 */
}
.chart-container {
  flex: 1 1 0;
  contain: size;
  width: 100%;
  min-height: 220px;
  padding-right: 40px; /* 新增：给右侧留出按钮空间，避免覆盖 */
}
.stat-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 8px;
  width: 100%;
}
.stat-subitems {
  display: grid;
  grid-auto-rows: 1fr;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 6px;
  padding-top: 8px;
  border-top: 1px solid #d0d0d0;
  flex: 1;
}
.subitem {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 6px 8px;
  background: #ffffff;
  border: 1px solid #e0e0e0;
  border-radius: 8px;
  box-shadow: 0 2px 8px rgba(0, 0, 0, 0.03);
  transition: all 0.2s ease;
  cursor: default;
}
.chart-header {
  margin-bottom: 4px;
}
.stat-value {
  font-size: 32px;
  font-weight: 700;
  color: #1a1a1a;
  line-height: 1.1;
  display: flex;
  align-items: baseline;
  gap: 6px;
}
.subitem-icon {
  width: 22px;
  height: 22px;
  border-radius: 5px;
  display: flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
  background-color: rgba(233, 30, 99, 0.1);
  color: #e91e63;
}
.stats-dashboard {
  min-height: 0;
  background-color: #ffffff;
  color: #333333;
  font-family: 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif;
  padding: 10px 0;
}
.dashboard-container {
  width: 100%;
  max-width: none;
  margin: 0 auto;
  padding: 0;
}
@media (max-width: 1700px) {
  .dashboard-container {
    max-width: none;
  }
}
@media (max-width: 992px) {
  .stats-overview {
    grid-template-columns: 1fr;
  }
}

.main-card {
  border-radius: 16px;
  box-shadow: 0 8px 30px rgba(0, 0, 0, 0.08);
  transition: all 0.3s ease;
  position: relative;
  /* overflow: hidden; */
  border: 1px solid #e0e0e0;
}
.primary-card {
  border-top: 4px solid #4caf50;
}
.main-card:hover {
  box-shadow: 0 12px 35px rgba(0, 0, 0, 0.12);
  border-color: #d0d0d0;
}
.stat-meta {
  font-size: 12px;
  color: #666666;
  text-transform: uppercase;
  letter-spacing: 0.6px;
  font-weight: 500;
}
.unit {
  font-size: 16px;
  color: #444444;
  font-weight: 500;
}
.stat-icon {
  width: 50px;
  height: 50px;
  border-radius: 15px;
  display: flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
  background-color: rgba(76, 175, 80, 0.15);
  color: #4caf50;
  transition: all 0.3s ease;
}
.main-card:hover .stat-icon {
  transform: scale(1.08);
}
.chart-title {
  font-size: 15px;
  font-weight: 600;
  color: #333;
  letter-spacing: 0.3px;
}
.collect-icon {
  background-color: rgba(255, 152, 0, 0.1);
  color: #ff9800;
}
.follow-icon {
  background-color: rgba(156, 39, 176, 0.1);
  color: #9c27b0;
}
.graphic-icon {
  background-color: rgba(255, 159, 64, 0.1);
  color: #d9091a;
}
.mix-icon {
  background-color: rgba(63, 81, 181, 0.1);
  color: #3f51b5;
}
.series-icon {
  background-color: rgba(0, 188, 212, 0.1);
  color: #00bcd4;
}
.subitem-meta {
  font-size: 11px;
  color: #666666;
  font-weight: 500;
  letter-spacing: 0.3px;
  flex: 1;
}
.subitem-value {
  font-size: 12px;
  font-weight: 600;
  color: #222222;
  display: flex;
  align-items: baseline;
  gap: 3px;
}
.split {
  font-size: 11px;
  color: #999999;
  margin: 0 1px;
}
@container (max-width: 410px) {
  .stat-value { font-size: clamp(20px, 8cqi, 30px); }
  .subitem {
    display: grid;
    grid-template-columns: 22px minmax(0, 1fr);
    row-gap: 2px;
    align-content: center;
  }
  .subitem-icon { grid-row: span 2; }
  .subitem-value { flex-wrap: wrap; }
}
.detailed-stats {
  background: #f5f5f5;
  border-radius: 12px;
  padding: 25px;
  box-shadow: 0 4px 20px rgba(0, 0, 0, 0.05);
}
.stats-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 25px;
}
.section-title {
  margin: 0;
  padding: 0;
  font-size: 18px;
  font-weight: 600;
  color: #333333;
}
.stats-content {
  animation: fadeIn 0.5s ease;
}
.authors-grid {
  display: grid;
  grid-template-columns: 1fr;
  gap: 15px;
}
.author-load-more {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 48px;
  margin-top: 12px;
  color: #8a94a6;
  font-size: 13px;
}
@media (min-width: 576px) {
  .authors-grid {
    grid-template-columns: repeat(3, 1fr);
  }
}
@media (min-width: 992px) {
  .authors-grid {
    grid-template-columns: repeat(5, 1fr);
  }
}
.author-card {
  cursor: pointer;
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 15px;
  background: #eeeeee;
  border-radius: 8px;
  transition: transform 0.2s ease, box-shadow 0.2s ease;
  box-shadow: 0 2px 10px rgba(0, 0, 0, 0.08);
}
.author-card:hover {
  transform: translateY(-3px);
  box-shadow: 0 4px 15px rgba(0, 0, 0, 0.12);
}
.author-info-row {
  display: flex;
  align-items: center;
  gap: 12px;
}
.author-avatar {
  width: 50px;
  height: 50px;
  border-radius: 50%;
  overflow: hidden;
  flex-shrink: 0;
}
.author-avatar img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}
.author-info {
  flex: 1;
  display: flex;
  flex-direction: column;
  gap: 3px;
}
.author-name {
  margin: 0;
  font-size: 16px;
  color: #333333;
}
.author-open-link {
  cursor: pointer;
}
.author-open-link:hover {
  color: #1677ff;
}
.author-stats {
  margin: 5px 0px;
  font-size: 12px;
  color: #666666;
  line-height: 1;
}
.author-gallery {
  display: flex;
  align-items: center;
  gap: 10px;
  width: 100%;
  padding: 0;
  min-height: 30px;
  background: transparent;
  border: 0;
  color: inherit;
  cursor: pointer;
}
.author-card:hover .author-progress { transform: scaleY(1.5); }
.author-progress {
  transition: transform .15s;
  height: 6px;
  background: #e0e0e0;
  border-radius: 3px;
  overflow: hidden;
  width: 100%;
}
.progress-bar {
  display: block;
  min-width: 3px;
  height: 100%;
  background: #4caf50;
  border-radius: 3px;
  transition: width 0.5s ease;
}
@keyframes fadeIn {
  from {
    opacity: 0;
    transform: translateY(10px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

.secondary-card {
  border-top: 4px solid #2196f3;
}
/* 空间卡片图标颜色 */
.secondary-card .stat-icon {
  background-color: rgba(33, 150, 243, 0.15);
  color: #2196f3;
}

html.dark-mode .secondary-card .stat-icon {
  background-color: rgba(33, 150, 243, 0.25);
}

html.dark-mode .stats-dashboard {
  background-color: #1a1a2e;
  color: #eaeaea;
}
html.dark-mode .main-card {
  border-color: rgba(255, 255, 255, 0.1);
  background-color: rgba(30, 30, 50, 0.9);
  box-shadow: 0 8px 30px rgba(0, 0, 0, 0.2);
}
html.dark-mode .main-card:hover {
  border-color: rgba(255, 255, 255, 0.15);
  box-shadow: 0 12px 35px rgba(0, 0, 0, 0.25);
}
html.dark-mode .stat-meta {
  color: #b0b0c3;
}
html.dark-mode .stat-value {
  color: #ffffff;
}
html.dark-mode .unit {
  color: #d0d0d0;
}
html.dark-mode .stat-icon {
  background-color: rgba(76, 175, 80, 0.25);
}
html.dark-mode .stat-subitems {
  border-top: 1px solid rgba(255, 255, 255, 0.1);
}
html.dark-mode .subitem {
  background: rgba(40, 40, 65, 0.7);
  border: 1px solid rgba(255, 255, 255, 0.05);
  box-shadow: 0 3px 12px rgba(0, 0, 0, 0.15);
}
html.dark-mode .subitem:hover {
  background: rgba(40, 40, 65, 0.9);
  border-color: rgba(255, 255, 255, 0.1);
  box-shadow: 0 5px 15px rgba(0, 0, 0, 0.2);
}
html.dark-mode .subitem-meta {
  color: #c0c0d3;
}
html.dark-mode .subitem-value {
  color: #ffffff;
}
html.dark-mode .split {
  color: #8888a8;
}
html.dark-mode .subitem-icon {
  background-color: rgba(233, 30, 99, 0.2);
}
html.dark-mode .collect-icon {
  background-color: rgba(255, 152, 0, 0.2);
}
html.dark-mode .follow-icon {
  background-color: rgba(156, 39, 176, 0.2);
}
html.dark-mode .graphic-icon {
  background-color: rgba(255, 159, 64, 0.2);
}
html.dark-mode .mix-icon {
  background-color: rgba(63, 81, 181, 0.2);
}
html.dark-mode .series-icon {
  background-color: rgba(0, 188, 212, 0.2);
}
html.dark-mode .chart-title {
  color: #eaeaea;
}
html.dark-mode .detailed-stats {
  background: rgba(30, 30, 50, 0.8);
}
html.dark-mode .section-title {
  color: #ffffff;
}
html.dark-mode .author-card {
  background: rgba(40, 40, 65, 0.6);
  box-shadow: none;
}
html.dark-mode .author-name {
  color: #ffffff;
}
html.dark-mode .author-stats {
  color: #b0b0c3;
}
html.dark-mode .author-progress {
  background: rgba(255, 255, 255, 0.1);
}

/* 新增：全屏按钮样式 */
.expanded-chart { position: relative; padding-right: 36px; }
.full-chart-container { height: 60vh; min-height: 460px; }
.fullscreen-btn {
  position: absolute;
  top: 5px;
  right: 5px;
  z-index: 10; /* 确保在图表上方显示 */
  width: 32px;
  height: 32px;
  border-radius: 8px;
  background-color: #ffffff;
  color: #666;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 0;
  transition: all 0.2s ease;
}

.fullscreen-btn.switch-chart {
  top: auto !important;
  bottom: 5px;
}
.fullscreen-btn:hover {
  background-color: #f5f5f5;
  color: #2196f3;
  border-color: #2196f3;
}

/* 暗黑模式下的全屏按钮样式 */
html.dark-mode .fullscreen-btn {
  background-color: rgba(40, 40, 65, 0.8);
  border-color: rgba(255, 255, 255, 0.1);
  color: #b0b0c3;
}

html.dark-mode .fullscreen-btn:hover {
  background-color: rgba(60, 60, 85, 0.8);
  color: #42a5f5;
  border-color: #42a5f5;
}

/* ===== 移动端最终覆盖：顶部统计固定一行 2 个 ===== */
@media (max-width: 576px) {
  .stats-dashboard {
    padding: 8px 0 !important;
  }

  .dashboard-container {
    width: 100% !important;
    max-width: 100% !important;
    padding: 0 8px !important;
  }

  .stats-overview {
    grid-template-columns: minmax(0, 1fr) !important;
    gap: 10px !important;
    margin-bottom: 12px !important;
  }

  .stats-left {
    min-width: 0 !important;
    padding: 10px !important;
  }

  /* 视频总数、存储总计：一行两个 */
  .stats-left .stat-header {
    display: grid !important;
    grid-template-columns: repeat(2, minmax(0, 1fr)) !important;
    gap: 8px !important;
    align-items: stretch !important;
    margin-bottom: 8px !important;
  }

  .stats-left .main-stat-item {
    box-sizing: border-box !important;
    width: auto !important;
    min-width: 0 !important;
    padding: 10px 8px !important;
    background: #fff !important;
    border: 1px solid #e8e8e8 !important;
    border-radius: 8px !important;
  }

  .stats-left .stat-meta {
    display: block !important;
    margin-bottom: 4px !important;
    font-size: 11px !important;
    line-height: 1.2 !important;
    white-space: nowrap !important;
  }

  .stats-left .stat-value {
    min-width: 0 !important;
    font-size: 22px !important;
    line-height: 1.15 !important;
    gap: 3px !important;
    white-space: nowrap !important;
  }

  .stats-left .unit {
    font-size: 13px !important;
  }

  /* 六个明细统计：固定一行两个 */
  .stats-left .stat-subitems {
    display: grid !important;
    grid-template-columns: repeat(2, minmax(0, 1fr)) !important;
    grid-auto-flow: row !important;
    gap: 8px !important;
    width: 100% !important;
    min-width: 0 !important;
    padding-top: 8px !important;
  }

  .stats-left .stat-subitems > .subitem {
    box-sizing: border-box !important;
    display: grid !important;
    grid-template-columns: 22px minmax(0, 1fr) !important;
    grid-template-areas:
      'icon label'
      'icon value' !important;
    column-gap: 6px !important;
    row-gap: 2px !important;
    width: auto !important;
    min-width: 0 !important;
    min-height: 62px !important;
    margin: 0 !important;
    padding: 8px !important;
    align-items: center !important;
  }

  .stats-left .subitem-icon {
    grid-area: icon !important;
    width: 22px !important;
    height: 22px !important;
    align-self: center !important;
  }

  .stats-left .subitem-icon svg {
    width: 14px !important;
    height: 14px !important;
  }

  .stats-left .subitem-meta {
    grid-area: label !important;
    min-width: 0 !important;
    font-size: 11px !important;
    line-height: 1.2 !important;
    white-space: nowrap !important;
    overflow: hidden !important;
    text-overflow: ellipsis !important;
  }

  .stats-left .subitem-value {
    grid-area: value !important;
    width: auto !important;
    min-width: 0 !important;
    padding-left: 0 !important;
    font-size: 11px !important;
    line-height: 1.2 !important;
    white-space: nowrap !important;
    overflow: hidden !important;
  }

  .stats-left .split {
    font-size: 10px !important;
  }

  .stats-right {
    padding: 8px !important;
  }

  .chart-container {
    min-height: 210px !important;
    padding-right: 28px !important;
  }

  .fullscreen-btn {
    top: 3px !important;
    right: 3px !important;
    width: 28px !important;
    height: 28px !important;
  }

  .detailed-stats {
    padding: 14px !important;
  }
}

/* 极窄屏仍保持两列 */
@media (max-width: 360px) {
  .stats-left .stat-header,
  .stats-left .stat-subitems {
    gap: 5px !important;
  }

  .stats-left .main-stat-item {
    padding: 8px 6px !important;
  }

  .stats-left .stat-value {
    font-size: 19px !important;
  }

  .stats-left .stat-subitems > .subitem {
    grid-template-columns: 20px minmax(0, 1fr) !important;
    column-gap: 4px !important;
    min-height: 58px !important;
    padding: 6px !important;
  }

  .stats-left .subitem-icon {
    width: 20px !important;
    height: 20px !important;
  }

  .stats-left .subitem-meta,
  .stats-left .subitem-value {
    font-size: 10px !important;
  }
}

/* 暗黑模式下移动端统计块背景 */
@media (max-width: 576px) {
  html.dark-mode .stats-left .main-stat-item {
    background: rgba(40, 40, 65, 0.7) !important;
    border-color: rgba(255, 255, 255, 0.08) !important;
  }
}

.modern.stats-dashboard {
  container-type:inline-size;
  color:var(--dy-text);
  background:var(--dy-bg);
  font-variant-numeric:tabular-nums;
}
.trend-title { font-size:13px; margin-bottom:8px; }
.modern .stats-overview { grid-template-columns:repeat(2,minmax(0,1fr)); gap:16px; margin-bottom:16px; }
.modern .chart-container { padding-right:0; }
.modern .stats-right, .modern .detailed-stats {
  padding:20px;
  border:1px solid var(--dy-border);
  border-radius:16px;
  background:var(--dy-card);
  box-shadow:none;
}
.modern .section-title, .modern .author-name { color:var(--dy-text); }
.modern .stats-header { margin-bottom:12px; }
.modern .authors-grid {
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 420px), 1fr));
  gap: 0 36px;
}
.modern .author-card {
  display:grid;
  grid-template-columns:32px minmax(0,1.4fr) 1fr;
  align-items:center;
  background:transparent;
  box-shadow:none;
  border-bottom:1px solid var(--dy-border);
  padding:12px 4px;
  border-radius:0;
  transform:none;
}
.stats-dashboard .author-card.visited {
  background: rgba(99, 90, 255, .13);
  box-shadow: inset 3px 0 var(--dy-accent, #635aff);
}
.stats-dashboard .author-card.visited .author-name { font-weight: 600; }
.modern .rank { background:var(--dy-tint); color:var(--dy-accent); font-size:12px; text-align:center; border-radius:6px; padding:3px; }
.modern .author-avatar { width:34px; height:34px; }
.modern .author-info, .modern .author-info-row { min-width:0; }
.modern .author-name { font-size:14px; white-space:nowrap; text-overflow:ellipsis; overflow:hidden; }
.modern .author-progress { background:var(--dy-tint); }
.modern .progress-bar { background:var(--dy-accent); }
@container (max-width: 840px) {
  .modern .stats-overview { grid-template-columns:minmax(0,1fr); }
  .modern .stats-right, .modern .detailed-stats { padding:12px; }
}
@container (max-width: 420px) {
  .modern .author-card { grid-template-columns:26px minmax(0,1fr) 32%; }
}
</style>

