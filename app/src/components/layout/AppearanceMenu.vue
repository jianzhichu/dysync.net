<script setup lang="ts">
import { SkinOutlined, CheckCircleFilled } from '@ant-design/icons-vue';
import { mode, skin } from '@/theme/appearance';

const themes = [{ id: 'classic', label: '经典紫' }, { id: 'aurora', label: '极光蓝' }] as const;
const modes = [{ id: 'day', label: '浅色' }, { id: 'night', label: '深色' }, { id: 'auto', label: '跟随系统' }] as const;
function reset() {
  skin.value = 'classic';
  mode.value = 'day';
}
</script>

<template>
  <a-popover trigger="click" placement="bottomRight" title="外观设置">
    <template #content>
      <div class="appearance-panel">
        <div class="choices">
          <button v-for="item in themes" :key="item.id" :class="item.id"
            :aria-pressed="skin === item.id" @click="skin = item.id">
            <span class="preview"></span>
            {{ item.label }} <CheckCircleFilled v-if="skin === item.id" />
          </button>
        </div>
        <div>显示模式</div>
        <div class="choices">
          <button v-for="item in modes" :key="item.id" :aria-pressed="mode === item.id"
            @click="mode = item.id">{{ item.label }}</button>
        </div>
        <button class="reset" @click="reset">恢复默认外观</button>
      </div>
    </template>
    <button class="appearance-trigger" aria-label="外观设置" title="外观设置"><SkinOutlined /></button>
  </a-popover>
</template>

<style scoped>
.appearance-trigger, .appearance-panel button { cursor:pointer; background:transparent; color:inherit; border:0; padding:0; }
.appearance-trigger { display:flex; font-size:20px; }
.appearance-panel { width:min(276px, 75vw); --accent:#722ed1; }
.choices { display:flex; gap:8px; margin:8px 0 16px; }
.choices button { flex:1; border:1px solid #9096aa55; padding:7px 3px; border-radius:9px; font-size:13px; }
.choices button:hover, .choices button[aria-pressed=true] { border-color:var(--accent); color:var(--accent); }
.preview { display:block; margin:2px 5px 7px; height:60px; border-radius:5px;
  background:linear-gradient(var(--sample),var(--sample)) 5% 24%/16% 12% no-repeat,
    linear-gradient(90deg,var(--sample) 65%,#31c7bc 65%) 82% 25%/55% 9% no-repeat,
    linear-gradient(90deg,#fff 20%,#eff1f7 20% 24%,#fff 24% 68%,#eff1f7 68% 72%,#fff 72%);
  border:4px solid #eff1f7; }
button.aurora .preview { --sample:#5046ff; }
button.classic .preview { --sample:#722ed1; background-color:#fafafa; border-color:#eee; }
:global(html.aurora .appearance-panel) { --accent:var(--dy-accent); }
:global(html.dark-mode:not(.aurora) .appearance-panel) { --accent:#ca9aff; }
.appearance-panel .reset { color:var(--accent); font-size:13px; }
</style>
