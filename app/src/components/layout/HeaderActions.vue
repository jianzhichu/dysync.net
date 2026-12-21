<script lang="ts" setup>
// 步骤2：声明父组件传递的 showSetting 事件（关键！）
const emits = defineEmits(['showSetting']);
import { ref, computed, onMounted, onBeforeUnmount, watch } from 'vue';
import { StepinHeaderAction } from 'stepin';
import AppearanceMenu from './AppearanceMenu.vue';
import DayNightSwitch from '@/components/switch/DayNightSwitch.vue';
import { TagsOutlined, CopyOutlined, GithubOutlined } from '@ant-design/icons-vue';
import Fullscreen from '../fullscreen/Fullscreen.vue';
import CookieExtensionDownload from './CookieExtensionDownload.vue';
import { useApiStore } from '@/store';
import { VERSION_CACHE_UPDATED_EVENT } from '@/store/coreapi';
import { buildVersionDisplay, compareVersionTags } from '@/utils/version';
import http from '@/store/http';
import Cookie from 'js-cookie';
import { hasUpdatedBuild, type UpdateAttempt } from '@/utils/updateProgress';
import { message, Popover, Badge } from 'ant-design-vue'; // 新增：导入 Badge 组件用于气泡提示

// 版本数据和当前版本状态
const dyVersions = ref<string[]>([]);
// 版本 popover 显隐控制
const versionPopoverVisible = ref<boolean>(false);
// 新增：是否有新版本（用于气泡提示）
const hasNewVersion = ref<boolean>(false);
interface ChannelUpdate { canCompare: boolean; hasUpdate: boolean; currentBuiltAt?: string; latestBuiltAt?: string; latestPushedAt?: string; source?: string; repository?: string; changelog?: string; message: string }
const channelUpdate = ref<ChannelUpdate>();
const channelChecking = ref(false);
// 手动刷新也做 30 秒节流，避免连续点击把 jzc.api 的限流打满。
let lastChannelRefreshAt = 0;
const currentTag = ref('');
const currentBuiltAt = ref<string>();
const versionListKnown = ref(false);
const latestTag = computed(() => currentTag.value.toLowerCase() === 'latest'
  ? currentTag.value : (dyVersions.value[0]?.replace(/（[^）]*）/g, '') || currentTag.value));
const updateChangelog = computed(() => (channelUpdate.value?.changelog ?? '')
  .split(/\r?\n|\|/)
  .map(item => item.trim())
  .filter(Boolean));
const isUpToDate = computed(() => !channelChecking.value && (currentTag.value.toLowerCase() === 'latest'
  ? channelUpdate.value?.canCompare === true && !channelUpdate.value.hasUpdate
  : versionListKnown.value && compareVersionTags(latestTag.value, currentTag.value) === 0));
const updaterEnabled = ref(false);
const updating = ref(false);
const updateSubmitted = ref(false);
const updateState = ref<'idle' | 'submitting' | 'waiting' | 'restarting' | 'complete' | 'unconfirmed' | 'failed'>('idle');
const updateDetail = ref('');
const updateBusy = computed(() => ['submitting', 'waiting', 'restarting'].includes(updateState.value));
const UPDATE_ATTEMPT_KEY = 'dysync:update-attempt';
let updateAttempt: UpdateAttempt | undefined;
let updatePollTimer: ReturnType<typeof setTimeout> | undefined;
let updatePollAbort: AbortController | undefined;
let updateMonitorDisposed = false;
function clearUpdateAttempt() {
  if (updatePollTimer) clearTimeout(updatePollTimer);
  updatePollAbort?.abort();
  updateAttempt = undefined;
  try { sessionStorage.removeItem(UPDATE_ATTEMPT_KEY); } catch { /* Storage may be disabled. */ }
}
function updateHeaders() {
  const headers: Record<string, string> = { 'Content-Type': 'application/json' };
  const token = Cookie.get('Authorization');
  if (token) headers.Authorization = token;
  return headers;
}
async function pollUpdate() {
  const attempt = updateAttempt;
  if (!attempt || updateMonitorDisposed) return;
  if (Date.now() - attempt.startedAt > 10 * 60 * 1000) {
    updateState.value = 'unconfirmed';
    updateDetail.value = '等待超时，尚未确认更新完成，请检查更新服务日志后刷新页面';
    clearUpdateAttempt();
    return;
  }
  const abort = new AbortController();
  updatePollAbort = abort;
  const timeout = setTimeout(() => abort.abort(), 5000);
  try {
    // Native fetch keeps expected restart disconnects out of global error notifications.
    const response = await fetch('/api/config/mytag', { headers: updateHeaders(), cache: 'no-store', signal: abort.signal });
    if (response.status === 401) {
      updateState.value = 'unconfirmed';
      updateDetail.value = '登录已失效，请重新登录后检查更新结果';
      clearUpdateAttempt();
      return;
    }
    if (!response.ok) throw new Error('Service unavailable');
    const result = await response.json();
    if (result.code !== 0) throw new Error('Status unavailable');
    if (updateMonitorDisposed || updateAttempt !== attempt) return;
    if (hasUpdatedBuild(attempt, result.data?.builtAt)) {
      updateState.value = 'complete';
      updateDetail.value = '新版本已启动，刷新页面即可使用';
      currentBuiltAt.value = result.data.builtAt;
      if (channelUpdate.value) channelUpdate.value = { ...channelUpdate.value, currentBuiltAt: result.data.builtAt, hasUpdate: false };
      hasNewVersion.value = false;
      clearUpdateAttempt();
      return;
    }
    updateState.value = 'waiting';
    updateDetail.value = '更新请求已提交，等待新版本启动…';
  } catch {
    if (!updateMonitorDisposed && updateAttempt === attempt) {
      updateState.value = 'restarting';
      updateDetail.value = '等待服务恢复连接…';
    }
  } finally { clearTimeout(timeout); }
  if (!updateMonitorDisposed && updateAttempt === attempt)
    updatePollTimer = setTimeout(pollUpdate, 3000);
}
onMounted(() => {
  try {
    const saved = JSON.parse(sessionStorage.getItem(UPDATE_ATTEMPT_KEY) || 'null');
    if (saved && typeof saved.startedAt === 'number' && Number.isFinite(saved.startedAt)
      && typeof saved.beforeBuiltAt === 'string' && typeof saved.targetBuiltAt === 'string') {
      updateAttempt = saved;
      updateSubmitted.value = true;
      updateState.value = 'waiting';
      updateDetail.value = '正在检查上次更新结果…';
      void pollUpdate();
    }
  } catch { /* Ignore unavailable or invalid session storage. */ }
});
onBeforeUnmount(() => { updateMonitorDisposed = true; if (updatePollTimer) clearTimeout(updatePollTimer); updatePollAbort?.abort(); });
async function refreshUpdaterAvailability() {
  updaterEnabled.value = false;
  try {
    const response = await http.request<any, { code: number; data: { enabled: boolean } }>('/api/version/update-capability', 'get', {}, { silent: true } as any);
    updaterEnabled.value = response.code === 0 && response.data?.enabled === true;
  } catch { updaterEnabled.value = false; }
}
onMounted(refreshUpdaterAvailability);
watch(versionPopoverVisible, (visible) => {
  if (visible) void refreshUpdaterAvailability();
});
async function installUpdate() {
  if (updating.value || updateSubmitted.value) return;
  updating.value = true;
  updateState.value = 'submitting';
  updateDetail.value = '正在提交更新请求…';
  const abort = new AbortController();
  const timeout = setTimeout(() => abort.abort(), 60000);
  try {
    const request = await fetch('/api/version/update', { method: 'POST', headers: updateHeaders(), body: '{}', signal: abort.signal });
    const response = await request.json();
    if (response.code !== 0) {
      if (response.data?.mayHaveStarted) {
        updateSubmitted.value = true;
        startUpdateMonitor();
        return;
      }
      updateState.value = 'failed';
      updateDetail.value = response.message || '更新请求失败，请重试';
      message.error(response.message || '更新请求失败，请重试');
      return;
    }
    updateSubmitted.value = true;
    startUpdateMonitor();
  } catch {
    // The app may stop before the submission response reaches the browser.
    updateSubmitted.value = true;
    startUpdateMonitor();
  } finally { clearTimeout(timeout); updating.value = false; }
}
function reloadUpdatedPage() { window.location.reload(); }
function startUpdateMonitor() {
  updateAttempt = {
    startedAt: Date.now(),
    beforeBuiltAt: currentBuiltAt.value || channelUpdate.value?.currentBuiltAt || '',
    targetBuiltAt: channelUpdate.value?.latestBuiltAt || ''
  };
  try { sessionStorage.setItem(UPDATE_ATTEMPT_KEY, JSON.stringify(updateAttempt)); } catch { /* Optional persistence. */ }
  updateState.value = 'waiting';
  updateDetail.value = '等待新版本启动，正在检查更新结果…';
  if (!updateMonitorDisposed) void pollUpdate();
}
async function refreshChannelUpdate(force = false) {
  const current = useApiStore().getCachedVer()?.data;
  if (current?.tag?.toLowerCase() !== 'latest' || current?.deploy !== 'docker') { channelUpdate.value = undefined; return; }
  const now = Date.now();
  if (force && now - lastChannelRefreshAt < 30000) force = false;
  lastChannelRefreshAt = now;
  channelChecking.value = true;
  try {
    const response = await http.request<any, { code: number; data: ChannelUpdate }>('/api/version/channel-update', 'get', { force }, { silent: true } as any);
    if (response.code === 0) channelUpdate.value = response.data;
  } catch {
    channelUpdate.value = { canCompare: false, hasUpdate: false, currentBuiltAt: current.builtAt, message: '暂时无法检查镜像更新' };
  } finally { channelChecking.value = false; }
  loadVersionFromCache();
}
// 手动获取版本时的加载状态
const versionLoading = ref<boolean>(false);
// 防止双击/连点：加载中或距上次点击不足 1 秒时不再发起第二遍请求。
const VERSION_FETCH_COOLDOWN_MS = 1000;
let lastVersionFetchAt = 0;

// 仓库地址常量
const gitRepos = ref([
  {
    name: 'Gitee',
    url: 'https://gitee.com/deathvicky/dysync.net',
    color: '#FF6600',
  },
  {
    name: 'GitHub',
    url: 'https://github.com/jianzhichu/dysync.net',
    color: '#6c35de',
  },
]);
const gitCopyLoading = ref<Record<string, boolean>>({});
const popoverVisible = ref<boolean>(false);

// 复制仓库地址方法（保留原有逻辑，无改动）
const copyGitUrl = (repo: { name: string; url: string; color: string }) => {
  gitCopyLoading.value[repo.url] = true;
  const doCopy = async () => {
    try {
      if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
        await navigator.clipboard.writeText(repo.url);
        message.success(`已复制 ${repo.name} 地址`);
        return;
      }

      const textarea = document.createElement('textarea');
      textarea.style.position = 'absolute';
      textarea.style.top = '-9999px';
      textarea.style.left = '-9999px';
      textarea.value = repo.url;
      document.body.appendChild(textarea);
      textarea.select();
      const success = document.execCommand('copy');
      document.body.removeChild(textarea);

      if (success) {
        message.success(`已复制 ${repo.name} 地址`);
      } else {
        throw new Error('execCommand 复制失败');
      }
    } catch (error) {
      message.warning(`复制 ${repo.name} 地址失败，请手动复制`);
      console.warn(`复制 ${repo.name} 地址失败：`, error);
    } finally {
      gitCopyLoading.value[repo.url] = false;
    }
  };

  doCopy();
};

// Only a higher comparable version can trigger the update indicator.
const handleVersionData = (rawData: string[]) => {
  const display = buildVersionDisplay(rawData, useApiStore().getCachedVer()?.data?.tag, channelUpdate.value);
  hasNewVersion.value = display.hasNewVersion;
  return display.versions;
};
// 将 checktag 的原始响应转换为页面展示数据。
const applyCheckTagResponse = (
  response: any
) => {
  if (
    response?.code === 0 &&
    Array.isArray(response.data)
  ) {
    versionListKnown.value = true;
    dyVersions.value =
      handleVersionData(response.data);
    return true;
  }

  dyVersions.value = [];
  versionListKnown.value = false;
  hasNewVersion.value = false;
  return false;
};

// 先显示缓存，再由本次页面启动请求更新当前版本。
const loadVersionFromCache = () => {
  const api = useApiStore();
  currentTag.value = api.getCachedVer()?.data?.tag || '';
  currentBuiltAt.value = api.getCachedVer()?.data?.builtAt;
  const cachedResponse = api.getCachedCheckTag();
  if (!applyCheckTagResponse(cachedResponse)) dyVersions.value = handleVersionData([]);
};

// 登录后的后台版本请求完成、或手动刷新完成后更新界面。
const handleVersionCacheUpdated = () => {
  const source = useApiStore().getCachedVer()?.data?.source;
  if (source && channelUpdate.value && channelUpdate.value.source !== source) {
    channelUpdate.value = undefined;
    void refreshChannelUpdate(true);
  }
  loadVersionFromCache();
};

// 手动点击“获取版本”：强制同时刷新 checktag 和 getver。
const showVersionNotification = async () => {
  const now = Date.now();
  if (versionLoading.value || channelChecking.value || now - lastVersionFetchAt < VERSION_FETCH_COOLDOWN_MS) {
    return;
  }

  lastVersionFetchAt = now;
  versionLoading.value = true;

  try {
    const result =
      await useApiStore().refreshVersionInfo(true);
    await refreshChannelUpdate(true);

    if (
      result.checkTag &&
      applyCheckTagResponse(result.checkTag)
    ) {
      versionPopoverVisible.value = true;

      if (result.errors.length > 0) {
        message.error(
          '部分版本信息获取失败，已显示可用数据'
        );
      }
    } else {
      message.error('获取版本列表失败');
    }
  } catch (error) {
    message.error('获取版本信息失败');
    console.error(error);
  } finally {
    versionLoading.value = false;
  }
};

// 全局注入加载动画样式
onMounted(() => {
  // F5 创建新的应用实例，重新获取当前部署版本。
  loadVersionFromCache();

  window.addEventListener(
    VERSION_CACHE_UPDATED_EVENT,
    handleVersionCacheUpdated
  );

  void useApiStore().refreshCurrentVersionOnce().then(() => refreshChannelUpdate()).catch((error) => {
    console.warn('刷新当前版本失败，保留缓存', error);
  });

  if (!document.querySelector('#custom-spin-style')) {
    const style = document.createElement('style');
    style.id = 'custom-spin-style';
    style.textContent = `
      @keyframes custom-spin {
        from { transform: rotate(0deg); }
        to { transform: rotate(360deg); }
      }
    `;
    document.head.appendChild(style);
  }
});

onBeforeUnmount(() => {
  window.removeEventListener(
    VERSION_CACHE_UPDATED_EVENT,
    handleVersionCacheUpdated
  );
});

// Git 弹窗控制方法
const showGit = () => {
  popoverVisible.value = !popoverVisible.value;
  console.log('打开开源地址弹窗');
};
</script>

<template>
  <StepinHeaderAction>
    <DayNightSwitch />
  </StepinHeaderAction>
  <StepinHeaderAction>
    <AppearanceMenu />
  </StepinHeaderAction>

  <!-- 版本查看：改造为 Badge 包裹图标，实现气泡提示 -->
  <StepinHeaderAction>
    <div class="action-item">
      <a-popover v-model:visible="versionPopoverVisible" placement="bottom" trigger="click" overlay-class="version-popover-overlay" @visible-change="(visible) => versionPopoverVisible = visible">
        <template #content>
          <div class="version-popover-content">
            <template v-if="!updateBusy && !updateSubmitted">
              <div v-if="channelChecking || versionLoading" class="version-notice" role="status">正在检查更新…</div>
              <div v-else-if="hasNewVersion" class="version-notice is-new" role="status"><span class="version-status-dot"></span>有新版本</div>
              <div v-else-if="isUpToDate" class="version-notice is-current" role="status"><span class="version-status-dot"></span>当前已是最新版</div>
              <div v-else class="version-notice" role="status">{{ channelUpdate?.message || '暂时无法检查更新' }}</div>
              <div v-if="!channelChecking && !versionLoading && hasNewVersion && updateChangelog.length" class="version-changelog" role="status">
                <div class="version-changelog-title">更新内容</div>
                <ul class="version-changelog-list">
                  <li v-for="(item, index) in updateChangelog" :key="index">{{ item }}</li>
                </ul>
              </div>
              <a-button v-if="!channelChecking && !versionLoading && updaterEnabled && channelUpdate?.canCompare && channelUpdate?.hasUpdate" class="version-update-button" type="primary" block @click="installUpdate">一键更新</a-button>
            </template>
            <div v-if="updateState !== 'idle'" class="version-update-progress" role="status" aria-live="polite">
              <div v-if="updateBusy || updateState === 'complete'" class="update-progress-track" :class="{ 'is-complete': updateState === 'complete', 'is-stopped': !updateBusy }" role="progressbar" :aria-valuenow="updateState === 'complete' ? 100 : undefined" aria-valuemin="0" aria-valuemax="100" :aria-label="updateDetail">
                <span></span>
              </div>
              <div class="version-check-status">{{ updateDetail }}</div>
              <a-button v-if="updateState === 'complete'" class="version-update-button" type="primary" block @click="reloadUpdatedPage">刷新页面</a-button>
            </div>
          </div>
        </template>
        <!-- <a-tooltip placement="bottom"> -->
        <template #title>
          <!-- <span>版本查看</span> -->
        </template>
        <!-- 改造：用 Badge 包裹图标，有新版时显示气泡提示 -->
        <a-badge :dot="hasNewVersion">
          <TagsOutlined
            class="action-icon"
            :class="{ 'is-checking': versionLoading }"
            :style="{
              animation: versionLoading
                ? 'custom-spin 1s linear infinite'
                : 'none'
            }"
            :title="versionLoading ? '正在获取版本…' : '获取版本'"
            :aria-disabled="versionLoading"
            @click="showVersionNotification"
          />
        </a-badge>
        <!-- </a-tooltip> -->
      </a-popover>
    </div>
  </StepinHeaderAction>

  <!-- Git 开源地址弹窗（保留原有实现） -->
  <CookieExtensionDownload />

  <StepinHeaderAction>
    <div class="action-item">
      <a-popover v-model:visible="popoverVisible" placement="bottom" trigger="click" overlay-class="git-popover-overlay" @visible-change="(visible) => popoverVisible = visible">
        <template #content>
          <div class="git-popover-content">
            <div class="git-repo-item" v-for="repo in gitRepos" :key="repo.url">
              <div class="git-repo-name" :style="{ color: repo.color }">
                <span class="git-repo-tag" :style="{ backgroundColor: repo.color }"></span>
                {{ repo.name }}
              </div>
              <div class="git-repo-url-wrapper">
                <a :href="repo.url" target="_blank" class="git-repo-url" :style="{ color: repo.color }" title="点击打开仓库地址">
                  {{ repo.url }}
                </a>
                <button class="git-copy-btn" :disabled="gitCopyLoading[repo.url]" @click.stop="copyGitUrl(repo)" title="复制仓库地址">
                  <CopyOutlined :style="{
                      fontSize: '12px',
                      color: gitCopyLoading[repo.url] ? '#d1d5db' : repo.color,
                      animation: gitCopyLoading[repo.url] ? 'custom-spin 1s linear infinite' : 'none'
                    }" />
                </button>
              </div>
            </div>
          </div>
        </template>
        <a-tooltip placement="bottom">
          <template #title>
            <span>项目开源地址</span>
          </template>
          <GithubOutlined class="action-icon" @click="showGit" />
        </a-tooltip>
      </a-popover>
    </div>
  </StepinHeaderAction>

  <StepinHeaderAction>
    <Fullscreen class="-mx-xs -my-sm h-[56px] px-xs py-sm flex items-center" target=".stepin-layout" />
  </StepinHeaderAction>
</template>

<style scoped lang="less">
/* 顶部按钮样式 */
.action-item {
  font-size: 20px;
  height: 100%;
  margin: 0 -8px;
  padding: 0 4px;
  line-height: 40px;
  display: flex;
  align-items: center;
  cursor: pointer;

  &:hover {
    color: #1890ff;
  }
}

.action-icon {
  font-size: 20px;
}
.action-icon.is-checking {
  pointer-events: none;
  cursor: wait;
}

:global(.version-popover-overlay .ant-popover-inner) {
  border-radius: 14px;
  box-shadow: 0 10px 36px rgba(30, 20, 60, 0.14);
}
:global(.version-popover-overlay .ant-popover-inner-content) {
  width: 320px;
  max-width: calc(100vw - 24px);
  padding: 22px;
  box-sizing: border-box;
}
.version-popover-content { width: 100%; font-size: 14px; line-height: 1.6; }
.version-notice { display: flex; align-items: center; gap: 9px; color: #8c8c8c; font-size: 14px; line-height: 1.6; }
.version-notice.is-new { color: #7c3aed; }
.version-notice.is-current { color: #389e0d; }
.version-status-dot { width: 7px; height: 7px; flex: 0 0 auto; border-radius: 50%; background: currentColor; }
.version-changelog {
  margin-top: 12px; padding: 10px 12px;
  background: #fafafa; border: 1px solid #f0f0f0; border-radius: 8px;
  max-height: 168px; overflow-y: auto;
}
.version-changelog-title { margin-bottom: 6px; color: #595959; font-size: 13px; font-weight: 600; }
.version-changelog-list { margin: 0; padding-left: 18px; color: #595959; font-size: 13px; line-height: 1.7; }
.version-changelog-list li + li { margin-top: 2px; }
.version-update-button {
  margin-top: 16px; height: 38px; border-radius: 8px;
  &:not(:disabled) { background: #7c3aed; border-color: #7c3aed; }
  &:not(:disabled):hover { background: #6d28d9; border-color: #6d28d9; }
}
.version-update-progress { margin-top: 0; }
.update-progress-track {
  height: 6px;
  border-radius: 6px;
  overflow: hidden;
  background: rgba(124, 58, 237, 0.12);
  span { display: block; height: 100%; width: 35%; border-radius: inherit; background: #7c3aed; animation: update-progress-slide 1.6s ease-in-out infinite; }
  &.is-stopped span { animation: none; width: 0; }
  &.is-complete span { animation: none; width: 100%; }
}
@keyframes update-progress-slide {
  from { transform: translateX(-110%); }
  to { transform: translateX(390%); }
}
@media (prefers-reduced-motion: reduce) {
  .update-progress-track:not(.is-stopped) span { animation: none; width: 35%; opacity: 0.6; }
}
.version-check-status { margin-top: 12px; font-size: 12px; color: #8c8c8c; }

/* Git Popover 样式 */
:deep(.git-popover-overlay) {
  .ant-popover-inner {
    padding: 16px;
    border-radius: 8px;
    box-shadow: 0 4px 12px rgba(0, 0, 0, 0.08);
    width: 360px;
  }

  .ant-popover-arrow-content {
    background-color: #fff;
    box-shadow: 0 2px 8px rgba(0, 0, 0, 0.06);
  }
}

.git-popover-content {
  width: 100%;
  box-sizing: border-box;
}

.git-repo-item {
  margin-bottom: 12px;

  &:last-child {
    margin-bottom: 0;
  }
}

.git-repo-name {
  display: flex;
  align-items: center;
  font-size: 14px;
  font-weight: 500;
  margin-bottom: 6px;
}

.git-repo-tag {
  display: inline-block;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  margin-right: 6px;
}

.git-repo-url-wrapper {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 8px 12px;
  background-color: #f9fafb;
  border-radius: 4px;
  font-size: 13px;
}

.git-repo-url {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  text-decoration: none;

  &:hover {
    text-decoration: underline;
    opacity: 0.8;
  }
}

.git-copy-btn {
  width: 24px;
  height: 24px;
  border: none;
  border-radius: 4px;
  background-color: transparent;
  cursor: pointer;
  display: flex;
  align-items: center;
  justify-content: center;
  margin-left: 8px;
  flex-shrink: 0;

  &:hover {
    background-color: rgba(0, 0, 0, 0.05);
  }

  &:disabled {
    cursor: not-allowed;
    opacity: 0.5;
  }
}

/* 根容器样式 */
.header-actions-root {
  display: flex;
  align-items: center;
  gap: 8px;
}
</style>
