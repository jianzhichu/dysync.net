<template>
  <AntConfigProvider :locale="zhCN">
  <ThemeProvider is-root v-bind="themeConfig" :apply-style="false">
    <stepin-view system-name="抖小云" :class="`${contentClass}`" :user="user" :navMode="navigation" :useTabs="useTabs" :themeList="themeList" v-model:show-setting="showSetting" v-model:theme="theme" @themeSelect="configTheme" logo-src="@/assets/logo.png" v-model:collapsed="open">
      <template #headerActions>
        <HeaderActions @showSetting="showSetting = true" />
      </template>
      <template #footer>
        <PageFooter />
      </template>
      <template #themeEditorTab>
        <a-tab-pane tab="其它" key="other">
          <Setting />
        </a-tab-pane>
      </template>

    </stepin-view>
  </ThemeProvider>
  <my-personal ref="personalRef" />
  </AntConfigProvider>
</template>

<script lang="ts" setup>
import { reactive, ref, computed, onMounted, onUnmounted } from 'vue';
import { ConfigProvider as AntConfigProvider, Modal } from 'ant-design-vue';
import http from '@/store/http';
import zhCN from 'ant-design-vue/es/locale/zh_CN';
import { useRouter } from 'vue-router';
import { useAccountStore, useMenuStore, useSettingStore, storeToRefs, useApiStore } from '@/store';
import avatar from '@/assets/avatar.png';
import { PageFooter, HeaderActions } from '@/components/layout';
import Setting from './components/setting';
import { LoginModal } from '@/pages/login';
import { MyPersonal } from '@/pages/personal';
import { appearanceColors } from '@/theme/appearance';
import { configTheme, themeList } from '@/theme';
import { ThemeProvider } from 'stepin';
// logout,profile
const { logout } = useAccountStore();
const showPersonalDrawer = ref<boolean>(false);
const personalRef = ref(null);
const emailRef = ref(null);
const open = ref(false);

const showSetting = ref(false);
const router = useRouter();

// useMenuStore().getMenuList();

const { navigation, useTabs, theme, contentClass } = storeToRefs(useSettingStore());
const themeConfig = computed(() => ({
  ...themeList.find(item => item.key === theme.value)?.config,
  color: appearanceColors.value,
}));

const user = reactive({
  name: 'douyin',
  avatar: avatar,
  menuList: [
    // { title: '个人中心', key: 'personal', icon: 'UserOutlined', onClick: () => router.push('/profile') },
    // { title: '设置', key: 'setting', icon: 'SettingOutlined', onClick: () => (showSetting.value = true) },
    // { type: 'divider' },
    {
      title: '个人设置',
      key: 'seting',
      icon: 'SmileOutlined',
      onClick: () => {
        personalRef.value.show(true);
      },
    },
    { type: 'divider' },

    // {
    //   title: '邮件通知',
    //   key: 'email',
    //   icon: 'BellOutlined',
    //   onClick: () => {
    //     emailRef.value.showEmail(true);
    //   },
    // },
    { type: 'divider' },
    {
      title: '退出登录',
      key: 'logout',
      icon: 'LogoutOutlined',
      onClick: () => logout().then(() => router.push('/login')),
    },
  ],
});

function openDashboardFromLogo(event: MouseEvent) {
  if (event.target instanceof Element && event.target.closest('.stepin-logo')) {
    router.push('/dashboard');
  }
}

onUnmounted(() => document.removeEventListener('click', openDashboardFromLogo));
async function checkLibraryTasks() {
  try {
    const res: any = await http.request<string, any>('/api/library/tasks/unacked', 'get');
    const list = Array.isArray(res?.data) ? res.data : [];
    if (!list.length) return;
    Modal.info({
      title: '视频管理后台任务已完成',
      width: 520,
      content: list
        .map((t: any) => `${t.title || t.type}：${t.status === 'done' ? '已完成' : '失败'}，${t.message || ''}`)
        .join('；'),
      okText: '知道了',
      onOk: () => {
        list.forEach((t: any) => {
          http.request('/api/library/tasks/' + t.id + '/ack', 'post_json', {}).catch(() => null);
        });
      },
    });
  } catch {
    // 未登录或旧版本后端时忽略
  }
}

onMounted(() => {
  document.addEventListener('click', openDashboardFromLogo);
  useApiStore()
    .apiUserInfo()
    .then((res) => {
      if (res.code === 0) {
        user.name = res.data?.userName;
        checkLibraryTasks();
      }
    });
});
</script>

<style lang="less">
.stepin-logo {
  cursor: pointer;
}
.stepin-view {
  ::-webkit-scrollbar {
    width: 4px;
    height: 4px;
    border-radius: 4px;
    background-color: theme('colors.primary.500');
  }

  ::-webkit-scrollbar-thumb {
    border-radius: 4px;
    background-color: theme('colors.primary.400');

    &:hover {
      background-color: theme('colors.primary.500');
    }
  }

  ::-webkit-scrollbar-track {
    box-shadow: inset 0 0 1px rgba(0, 0, 0, 0);
    border-radius: 4px;
    background: theme('backgroundColor.layout');
  }
  .system-name {
    color: #722ed1 !important;
    margin-left: 0em !important;
  }
  .stepin-tabs-view-head .ant-tabs-extra-content {
    display: none !important;
  }
}

html {
  width: 100%;
  max-width: 100%;
  height: 100vh;
  overflow: hidden !important;
}

body {
  margin: 0;
  width: 100%;
  max-width: 100%;
  height: 100vh;
  overflow: hidden !important;
}

#stepin-app {
  width: 100%;
  max-width: 100%;
  height: 100%;
  overflow: hidden !important;
}
.stepin-img-checkbox {
  @apply transition-transform;
  &:hover {
    @apply scale-105 ~"-translate-y-[2px]";
  }
  img {
    @apply shadow-low rounded-md transition-transform;
  }
}
</style>
