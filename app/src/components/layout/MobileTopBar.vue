<template>
  <header class="mobile-top-bar">
    <div class="mobile-top-bar__brand">
      <img src="/logo.png" alt="" aria-hidden="true" />
      <div>
        <span>抖小云</span>
        <strong>{{ title }}</strong>
      </div>
    </div>
    <button type="button" class="mobile-top-bar__profile" aria-label="打开个人设置" @click="$emit('profile')">
      <UserOutlined />
    </button>
  </header>
</template>

<script lang="ts" setup>
import { computed } from 'vue';
import { useRoute } from 'vue-router';
import { UserOutlined } from '@ant-design/icons-vue';

defineEmits<{ (event: 'profile'): void }>();
const route = useRoute();
const title = computed(() => String(route.meta.mobileTitle || route.name || '抖小云'));
</script>

<style lang="less">
.mobile-top-bar {
  position: fixed;
  z-index: 900;
  top: 0;
  right: 0;
  left: 0;
  display: none;
  align-items: center;
  justify-content: space-between;
  min-height: calc(54px + env(safe-area-inset-top));
  padding: env(safe-area-inset-top) 14px 0;
  border-bottom: 1px solid rgba(99, 102, 241, 0.1);
  background: rgba(255, 255, 255, 0.94);
  box-shadow: 0 5px 18px rgba(15, 23, 42, 0.05);
  backdrop-filter: blur(16px);
}

.mobile-top-bar__brand { display: flex; align-items: center; min-width: 0; gap: 10px; }
.mobile-top-bar__brand img { width: 34px; height: 34px; border-radius: 10px; }
.mobile-top-bar__brand div { display: grid; min-width: 0; }
.mobile-top-bar__brand span { color: #8b5cf6; font-size: 10px; font-weight: 700; letter-spacing: 0.08em; }
.mobile-top-bar__brand strong { overflow: hidden; color: #172033; font-size: 16px; text-overflow: ellipsis; white-space: nowrap; }
.mobile-top-bar__profile {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 44px;
  height: 44px;
  border: 0;
  border-radius: 14px;
  background: #f4f1ff;
  color: #722ed1;
  font-size: 20px;
  touch-action: manipulation;
}
.mobile-top-bar__profile:active { background: #e9e1ff; transform: scale(0.96); }

@media (max-width: 768px) { .mobile-top-bar { display: flex; } }
html.dark-mode .mobile-top-bar { border-bottom-color: rgba(255, 255, 255, 0.08); background: rgba(22, 22, 39, 0.95); }
html.dark-mode .mobile-top-bar__brand strong { color: rgba(255, 255, 255, 0.9); }
html.dark-mode .mobile-top-bar__profile { background: #2d2545; color: #c4b5fd; }
</style>
