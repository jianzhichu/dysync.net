<script setup lang="ts">
import { computed } from 'vue';
import { mode, dark } from '@/theme/appearance';

const _value = computed(() => dark.value ? 'night' : 'day');
function toggle() {
  mode.value = dark.value ? 'day' : 'night';
}
</script>

<template>
    <div role="switch" aria-label="深色模式" :aria-checked="dark" tabindex="0"
      @keydown.enter.prevent="toggle" @keydown.space.prevent="toggle" @click="toggle" class="bg-fill-2 day-night-switch hover:border-border relative border-border-2 text-lg rounded-full border border-solid flex items-center">
      <div :class="`spot transition-[left] duration-300 h-full absolute rounded-full bg-container ${_value}`"></div>
      <svg class="day-night-switch-item" :class="{ checked: !dark }" viewBox="0 0 24 24" aria-hidden="true">
        <circle cx="12" cy="12" r="6" />
        <path d="M12 1v2m0 18v2M1 12h2m18 0h2M4 4l1.5 1.5m13 13L20 20M4 20l1.5-1.5m13-13L20 4" />
      </svg>
      <svg class="day-night-switch-item" :class="{ checked: dark }" viewBox="0 0 24 24" aria-hidden="true">
        <path d="M21 14A9 9 0 0 1 10 3a9.2 9.2 0 1 0 11 11Z" />
      </svg>
    </div>
</template>

<style scoped lang="less">
.day-night-switch {
  .spot {
    width: calc(50% - 1px);
    z-index: 1;
    left: 0;
    &.night {
      left: calc(50% + 1px);
      @apply bg-layout;
    }
  }

  &-item {
    width: 24px;
    height: 24px;
    stroke: currentColor;
    stroke-width: 1.6;
    fill: none;
    @apply z-20 bg-transparent p-xxs rounded-full text-disabled ~"last:ml-[2px]";
    &.checked {
      @apply text-text;
    }
  }
}
</style>