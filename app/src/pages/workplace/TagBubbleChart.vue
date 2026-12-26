<template>
  <div class="bubbles" :class="{ expanded }">
    <div class="toolbar">
      <div class="range-heading">
        <strong>{{ days ? '近' + days + '天' : '全部' }} · 分类同步量</strong>
        <div class="range-options" role="group" aria-label="气泡图统计范围">
          <button v-for="range in ranges" :key="range.days" type="button"
            :aria-pressed="(days ?? 0) === range.days"
            @click="emit('update:days', range.days)">{{ range.label }}</button>
        </div>
      </div>
      <span class="key"><i></i><i></i><i></i>气泡越大，占用空间越多</span>
    </div>
    <div v-if="status" class="status">{{ status }}</div>
    <div v-else ref="canvas" class="plot"></div>
  </div>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue';
import * as echarts from 'echarts';

const props = defineProps<{
  days?: number;
  expanded?: boolean;
  status: string;
  data?: { name: string; count: number; bytes: number }[];
}>();
const emit = defineEmits<{ (e: 'update:days', days: number): void }>();
const ranges = [{ days: 0, label: '全部' }, { days: 7, label: '近7天' }, { days: 30, label: '近30天' }];
const canvas = ref<HTMLDivElement>();
const palette = [
  ['#a0f3fa', '#15b2c9'], ['#ffb5b9', '#ed516a'], ['#a7cfff', '#4877e7'],
  ['#cfc1ff', '#885ce2'], ['#91efd4', '#17ae8d'], ['#ffe3a3', '#ef9738'],
].map(([light, base]) => ({
  color: new echarts.graphic.RadialGradient(0.32, 0.25, 0.78, [
    { offset: 0, color: light }, { offset: 1, color: base },
  ]),
  shadowColor: base + '48', shadowBlur: 5, shadowOffsetY: 2, opacity: 0.82,
}));

watch([canvas, () => props.data], ([el, data], _, cleanup) => {
  if (!el || !data) return;
  const maxBytes = data.reduce((max, tag) => Math.max(max, tag.bytes), 1);
  // 对数轴不能直接表示 0。存在零大小分类时统一平移，刻度和提示还原原值。
  const offset = data.some(tag => tag.bytes === 0) ? 1 : 0;
  const points = data.map((tag, i) => {
    // 同一标签在不同时间范围使用相同颜色。
    let hash = 0;
    for (const char of tag.name) hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
    return {
      name: tag.name,
      value: [tag.bytes / tag.count / 1e6 + offset, tag.count, tag.bytes],
      itemStyle: palette[hash % palette.length],
      rippleEffect: { period: 3 + (i % 7) * 0.35 },
    };
  });
  const chart = echarts.init(el);
  function render() {
    const dark = document.documentElement.classList.contains('dark-mode');
    const color = dark ? '#c3cde1' : '#576680';
    const diameter = Math.min(props.expanded ? 96 : 66, chart.getWidth() * .13, chart.getHeight() * .23);
    const splitLine = { lineStyle: { color: dark ? '#394159' : '#e3eaf3', type: 'dashed' as const } };
    const size = (bytes: number) => Math.max(7, diameter * Math.sqrt(bytes / maxBytes));
    const axis = (dim: 0 | 1, pixels: number) => {
      const logs = points.map(p => Math.log2(p.value[dim]));
      const low = Math.min(...logs);
      const high = Math.max(...logs);
      // 在对数空间按气泡半径留边，避免最大值固定多占 22%。
      const span = Math.max(1, high - low);
      let min = (low + high - span) / 2;
      let max = min + span;
      const step = span / Math.max(1, pixels - diameter - 8);
      points.forEach((p, i) => {
        const pad = (size(p.value[2]) / 2 + 3) * step;
        min = Math.min(min, logs[i] - pad);
        max = Math.max(max, logs[i] + pad);
      });
      return {
        type: 'log' as const, logBase: 2, splitLine, min: 2 ** min, max: 2 ** max,
        nameTextStyle: { color }, splitNumber: 12,
        axisLabel: {
          color, hideOverlap: true, showMinLabel: false, showMaxLabel: false,
          formatter: (v: number) => String(Number((v - (dim === 0 ? offset : 0)).toPrecision(4))),
        },
      };
    };
    const xAxis = axis(0, chart.getWidth() - 66);
    const logSpan = Math.log2(xAxis.max / xAxis.min);
    chart.setOption<echarts.EChartsOption>({
      animation: true,
      grid: { top: 34, left: 12, bottom: 33, right: 20, containLabel: true },
      tooltip: {
        confine: true, renderMode: 'richText', backgroundColor: 'rgba(24,32,53,.93)',
        borderWidth: 0, padding: [10, 14], textStyle: { color: '#fff', lineHeight: 21 },
        formatter: (p: any) => {
          const [, count, bytes] = p.value;
          const average = bytes / count / 1e6;
          const size = bytes >= 1e9 ? (bytes / 1e9).toFixed(2) + ' GB' : (bytes / 1e6).toFixed(2) + ' MB';
          return [p.name, '同步数量  ' + count + ' 条', '平均大小  ' + average.toFixed(2) + ' MB',
            '文件总量  ' + size].join('\n');
        },
      },
      xAxis: { ...xAxis, name: '平均文件大小 (MB) · 对数刻度', nameLocation: 'middle', nameGap: 29 },
      yAxis: { ...axis(1, chart.getHeight() - 90), name: '同步数量', nameGap: 12 },
      series: [{
        type: 'effectScatter', data: points, encode: { x: 0, y: 1 }, clip: false,
        rippleEffect: { number: 2, scale: 1.55, brushType: 'stroke' },
        animationDuration: 580,
        animationEasing: 'backOut',
        // 按对数轴上的水平位置依次弹出，分类增多时总时长保持不变。
        animationDelay: (i: number) => 480 * Math.log2(points[i].value[0] / xAxis.min) / logSpan,
        symbolSize: (value: number[]) => size(value[2]),
        emphasis: {
          scale: 1.12,
          itemStyle: { shadowBlur: 12, borderColor: '#fff', borderWidth: 1.5 },
        },
      }],
    });
  }
  render();
  const observer = new ResizeObserver(() => {
    if (el.clientWidth === chart.getWidth() && el.clientHeight === chart.getHeight()) return;
    chart.resize();
    render();
  });
  observer.observe(el);
  const theme = new MutationObserver(render);
  theme.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
  cleanup(() => {
    theme.disconnect();
    observer.disconnect();
    chart.dispose();
  });
}, { flush: 'post' });
</script>

<style scoped>
.range-heading { display:flex; align-items:center; flex-wrap:wrap; gap:8px 12px; }
.range-options { display:flex; gap:2px; padding:3px; border:1px solid #9096aa33; border-radius:8px; }
.range-options button { color:inherit; background:transparent; border:0; border-radius:5px; padding:4px 10px; font-size:12px; cursor:pointer; white-space:nowrap; }
.range-options button:hover { background:#9096aa18; }
.range-options button[aria-pressed=true] { color:#722ed1; background:#722ed112; }
.range-options button:focus-visible { outline:2px solid currentColor; outline-offset:1px; }
:global(html.dark-mode) .range-options button[aria-pressed=true] { color:#d0a8ff; background:#b17aff24; }
:global(html.aurora) .range-options button[aria-pressed=true] { color:var(--dy-accent); background:var(--dy-tint); }
.bubbles { flex: 1; display: flex; flex-direction: column; padding-right: 30px; container-type: inline-size; }
.key { display: flex; align-items: center; gap: 4px; font-size: 12px; opacity: .75; }
.key i { width: 6px; height: 6px; border-radius: 50%; background: radial-gradient(circle at 30% 25%, #a0f3fa, #15b2c9); }
.key i:nth-child(2) { width: 10px; height: 10px; }
.key i:last-child { width: 15px; height: 15px; margin-right: 3px; }
@container (max-width: 465px) { .key { display: none; } }
.expanded { height: 60vh; min-height: 460px; padding-right: 0; }
.toolbar { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 4px; font-size: 13px; }
.plot, .status { flex: 1; min-height: 240px; }
.plot { contain: size; }
.status { display: grid; place-items: center; opacity: .7; }
</style>
