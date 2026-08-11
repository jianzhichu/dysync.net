<template>
  <nav class="mobile-bottom-nav" aria-label="移动端主导航">
    <button
      v-for="item in primaryItems"
      :key="item.path"
      type="button"
      class="mobile-nav-item"
      :class="{ active: route.path === item.path || route.path.startsWith(`${item.path}/`) }"
      @click="go(item.path)"
    >
      <component :is="item.icon" />
      <span>{{ item.label }}</span>
    </button>
    <button type="button" class="mobile-nav-item" :class="{ active: moreActive }" @click="moreVisible = true">
      <AppstoreOutlined />
      <span>更多</span>
    </button>
  </nav>

  <a-drawer
    v-model:visible="moreVisible"
    title="更多功能"
    placement="bottom"
    :height="420"
    :z-index="1300"
    destroy-on-close
    class="mobile-more-drawer"
  >
    <div class="mobile-more-grid">
      <button v-for="item in moreItems" :key="item.path" type="button" @click="go(item.path)">
        <component :is="item.icon" />
        <span>{{ item.label }}</span>
        <RightOutlined />
      </button>
      <button type="button" @click="openProfile">
        <UserOutlined />
        <span>个人设置</span>
        <RightOutlined />
      </button>
      <button type="button" class="danger" @click="logoutNow">
        <LogoutOutlined />
        <span>退出登录</span>
        <RightOutlined />
      </button>
    </div>
  </a-drawer>
</template>

<script lang="ts" setup>
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { useAccountStore } from '@/store';
import {
  AppstoreOutlined,
  DashboardOutlined,
  HeartOutlined,
  LogoutOutlined,
  ProfileOutlined,
  RightOutlined,
  SafetyCertificateOutlined,
  SettingOutlined,
  SwapOutlined,
  UnorderedListOutlined,
  UserOutlined,
} from '@ant-design/icons-vue';

const emit = defineEmits<{ (event: 'profile'): void }>();
const route = useRoute();
const router = useRouter();
const moreVisible = ref(false);

const primaryItems = [
  { path: '/dashboard', label: '看板', icon: DashboardOutlined },
  { path: '/workplace', label: '记录', icon: SwapOutlined },
  { path: '/tasks', label: '任务', icon: ProfileOutlined },
  { path: '/follow', label: '关注', icon: HeartOutlined },
];

const moreItems = [
  { path: '/cok', label: '抖音授权', icon: SafetyCertificateOutlined },
  { path: '/set', label: '系统配置与存储', icon: SettingOutlined },
  { path: '/logs', label: '系统日志', icon: UnorderedListOutlined },
];

const moreActive = computed(() => moreItems.some((item) => route.path === item.path || route.path.startsWith(`${item.path}/`)));

watch(() => route.fullPath, () => {
  moreVisible.value = false;
});

const go = (path: string) => {
  moreVisible.value = false;
  if (route.path !== path) router.push(path);
};

const openProfile = () => {
  moreVisible.value = false;
  emit('profile');
};

const logoutNow = async () => {
  moreVisible.value = false;
  await useAccountStore().logout();
  await router.push('/login');
};
</script>

<style lang="less">
.mobile-bottom-nav {
  position: fixed;
  right: 0;
  bottom: 0;
  left: 0;
  z-index: 900;
  display: none;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  min-height: calc(62px + env(safe-area-inset-bottom));
  padding: 5px 8px calc(5px + env(safe-area-inset-bottom));
  border-top: 1px solid rgba(15, 23, 42, 0.1);
  background: rgba(255, 255, 255, 0.96);
  box-shadow: 0 -6px 24px rgba(15, 23, 42, 0.08);
  backdrop-filter: blur(14px);
}

.mobile-nav-item {
  display: flex;
  align-items: center;
  flex-direction: column;
  justify-content: center;
  gap: 2px;
  min-width: 0;
  min-height: 52px;
  padding: 3px;
  border: 0;
  background: transparent;
  color: #64748b;
  font-size: 11px;
}

.mobile-nav-item .anticon {
  font-size: 21px;
}

.mobile-nav-item.active {
  color: #722ed1;
  font-weight: 600;
}

.mobile-more-drawer .ant-drawer-content {
  border-radius: 22px 22px 0 0;
}

.mobile-more-drawer .ant-drawer-body {
  padding: 4px 16px calc(18px + env(safe-area-inset-bottom));
}

.mobile-more-grid {
  display: grid;
  gap: 4px;
}

.mobile-more-grid button {
  display: grid;
  grid-template-columns: 28px minmax(0, 1fr) 20px;
  align-items: center;
  min-height: 52px;
  padding: 0 8px;
  border: 0;
  border-bottom: 1px solid #f1f5f9;
  background: transparent;
  color: #334155;
  text-align: left;
}

.mobile-more-grid button > .anticon:first-child {
  color: #722ed1;
  font-size: 18px;
}

.mobile-more-grid button > .anticon:last-child {
  color: #94a3b8;
  font-size: 12px;
}

.mobile-more-grid button.danger,
.mobile-more-grid button.danger > .anticon:first-child {
  color: #ff4d4f;
}

@media (max-width: 768px) {
  .mobile-bottom-nav {
    display: grid;
  }

  body.has-mobile-bottom-nav .stepin-tabs-view-content-main,
  body.has-mobile-bottom-nav .stepin-view-main {
    padding-bottom: calc(76px + env(safe-area-inset-bottom)) !important;
  }
}

html.dark-mode .mobile-bottom-nav {
  border-top-color: #303247;
  background: rgba(22, 22, 39, 0.96);
}

html.dark-mode .mobile-more-grid button {
  border-bottom-color: #303247;
  color: rgba(255, 255, 255, 0.86);
}
</style>
