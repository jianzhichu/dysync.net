<script lang="ts" setup>
import { FormInstance } from 'ant-design-vue';
import { reactive, ref, computed, onMounted, nextTick } from 'vue';
import {
  SearchOutlined,
  PlusOutlined,
  ExclamationCircleOutlined,
  StopOutlined,
  DeleteOutlined,
  QrcodeOutlined,
  ExpandOutlined,
} from '@ant-design/icons-vue';
import { useApiStore } from '@/store';
import { message } from 'ant-design-vue';
import { useRouter } from 'vue-router';
import http from '@/store/http';
import QrLoginModal from './QrLoginModal.vue';
import type { QrLoginResult } from './QrLoginModal.vue';

import { StarOutlined } from '@ant-design/icons-vue';
interface UpSecUserIdItem {
  uper?: string;
  uid?: string;
  syncAll: boolean;
}

type DataItem = {
  id?: string;
  userName?: string;
  cookies?: string;
  savePath?: string;
  favSavePath?: string;
  secUserId?: string;
  status?: number;
  statusMsg?: string;
  _isNew?: boolean;
  upSecUserIdsJson?: UpSecUserIdItem[];
  upSecUserIds?: string;
  upSavePath?: string;
  useCollectFolder?: boolean;
  downMix?: boolean;
  downSeries?: boolean;
  mixPath?: string;
  seriesPath?: string;
  downCollect?: boolean;
  downFavorite?: boolean;
  downFollowd?: boolean;
};

const loading = ref(false);
const dataSource = ref<DataItem[]>([]);

const NEW_ACCOUNT = '__new__';
const activeAccountKey = ref('');
const drafts = new Map<string, DataItem>();
const accountTabs = computed(() => [
  ...dataSource.value.map(record => ({ key: record.id!, label: record.userName || '未命名账号' })),
  ...(activeAccountKey.value === NEW_ACCOUNT || dataSource.value.length === 0 ? [{ key: NEW_ACCOUNT, label: '新增账号' }] : [])
]);
const activeAccount = computed(() => dataSource.value.find(record => record.id === activeAccountKey.value));

function rememberDraft() {
  if (activeAccountKey.value) drafts.set(activeAccountKey.value, JSON.parse(JSON.stringify(form)));
}
function selectAccount(key: string, remember = true) {
  if (remember) rememberDraft();
  if (showDrawer.value) closeDrawer();
  const record = dataSource.value.find(item => item.id === key);
  activeAccountKey.value = record?.id || NEW_ACCOUNT;
  reset();
  copyObject(form, drafts.get(activeAccountKey.value) || record);
  form._isNew = activeAccountKey.value === NEW_ACCOUNT;
  cookieId.value = record?.id || '';
  void nextTick(() => accountForms.get(activeAccountKey.value)?.clearValidate());
}
function addNew() { selectAccount(NEW_ACCOUNT); }
function cancel() {
  drafts.delete(activeAccountKey.value);
  selectAccount(activeAccountKey.value, false);
}
async function GetRecords(preferredId?: string, resetActive = false) {
  if (loading.value) return;
  if (!resetActive) rememberDraft();
  loading.value = true;
  try {
    const records: DataItem[] = [];
    let pageIndex = 1;
    while (true) {
      const res = await useApiStore().CookiePageList({ pageIndex, pageSize: 100 });
      if (res.code !== 0) throw new Error(res.message || '账号加载失败');
      const page = res.data.data as DataItem[];
      records.push(...page);
      if (!page.length || records.length >= res.data.total) break;
      pageIndex++;
    }
    dataSource.value = records;
    const key = preferredId || activeAccountKey.value;
    const nextKey = records.some(record => record.id === key) || key === NEW_ACCOUNT
      ? key : records[0]?.id || NEW_ACCOUNT;
    if (resetActive) drafts.delete(nextKey);
    selectAccount(nextKey, false);
  } catch (error: any) {
    message.error(error?.message || '账号加载失败，请稍后重试');
  } finally { loading.value = false; }
}

const newCookie = (cookie?: DataItem) => {
  if (!cookie) {
    cookie = { _isNew: true };
  }
  cookie.userName = undefined;
  cookie.cookies = undefined;
  cookie.savePath = undefined;
  cookie.favSavePath = undefined;
  cookie.secUserId = undefined;
  cookie.status = 0;
  cookie.id = '0';
  cookie.upSecUserIdsJson = undefined;
  cookie.upSavePath = undefined;
  cookie.useCollectFolder = false;
  cookie.downMix = false;
  cookie.downSeries = false;
  cookie.mixPath = undefined;
  cookie.seriesPath = undefined;
  cookie.downCollect = false;
  cookie.downFavorite = false;
  cookie.downFollowd = false;
  return cookie;
};

const copyObject = (target: any, source?: any) => {
  if (!source) {
    return target;
  }
  Object.keys(target).forEach((key) => (target[key] = source[key]));
};

const form = reactive<DataItem>(newCookie());

function reset() {
  return newCookie(form);
}

// A previous tab can unmount after the next tab has registered its form.
const accountForms = new Map<string, FormInstance>();
function setFormModel(key: string, instance: unknown) {
  if (instance) accountForms.set(key, instance as FormInstance);
  else accountForms.delete(key);
}
const showCookieEditor = ref(false);
const cookieEditorDraft = ref('');
let cookieEditorAccountKey = '';
function openCookieEditor() {
  cookieEditorAccountKey = activeAccountKey.value;
  cookieEditorDraft.value = form.cookies || '';
  showCookieEditor.value = true;
}
function applyCookieEditor() {
  if (cookieEditorAccountKey !== activeAccountKey.value) {
    message.error('账号已切换，请重新打开 Cookie 编辑框');
    showCookieEditor.value = false;
    return;
  }
  form.cookies = cookieEditorDraft.value;
  showCookieEditor.value = false;
}

const qrLoginAvailable = ref(false);
const router = useRouter();
const unifiedRootEnabled = ref(false);
const unifiedRootPath = ref('/app/all');
async function loadUnifiedRootState() {
  try {
    const res: any = await http.request<string, any>('/api/library/settings', 'get');
    if (res?.code === 0 && res.data) {
      unifiedRootEnabled.value = res.data.unifiedRootEnabled === true;
      unifiedRootPath.value = res.data.unifiedRootPath || '/app/all';
    }
  } catch {
    // 读取失败时保持关闭，不影响原目录编辑
  }
}
function goUnifiedRootSetting() {
  router.push({ path: '/set', query: { tab: 'storage', focus: 'unified-root' } });
}
onMounted(async () => {
  loadUnifiedRootState();
  try {
    const res = await useApiStore().QrLoginAvailable();
    qrLoginAvailable.value = res.data?.available === true;
  } catch {
    qrLoginAvailable.value = false;
  }
});

const showQrLogin = ref(false);
const qrLoginRecord = ref<DataItem | null>(null);
const pendingCookieRecord = ref<DataItem | null>(null);
const pendingQrResult = ref<QrLoginResult | null>(null);
const showCookiePreview = ref(false);
const resetCookieLoading = ref(false);

// 扫码成功后先预览 Cookie，用户确认后再覆盖所选账号的 Cookie。
const onQrLoginSuccess = (result: QrLoginResult) => {
  pendingCookieRecord.value = qrLoginRecord.value;
  pendingQrResult.value = result;
  showCookiePreview.value = true;
};

const startQrLoginForRecord = (record: DataItem) => {
  if (!qrLoginAvailable.value) return;
  qrLoginRecord.value = record;
  showQrLogin.value = true;
};

const clearCookiePreview = () => {
  if (resetCookieLoading.value) return;
  showCookiePreview.value = false;
  pendingCookieRecord.value = null;
  pendingQrResult.value = null;
};

const confirmFastResetCookie = async () => {
  const record = pendingCookieRecord.value;
  const cookie = pendingQrResult.value?.cookie;
  if (!record?.id || !cookie) {
    message.error('扫码结果或 Cookie 账号信息已失效，请重新扫码');
    return;
  }

  resetCookieLoading.value = true;
  try {
    const res = await useApiStore().FastResetCookie({ id: record.id, cookie });
    if (res.code === 0) {
      if (activeAccountKey.value === record.id) form.cookies = cookie;
      const draft = drafts.get(record.id);
      if (draft) draft.cookies = cookie;
      message.success(`已更新【${record.userName || '该账号'}】的 Cookie`);
      showCookiePreview.value = false;
      pendingCookieRecord.value = null;
      pendingQrResult.value = null;
      GetRecords();
    } else {
      message.error(res.message || 'Cookie 更新失败');
    }
  } catch (err: any) {
    message.error(err?.message || 'Cookie 更新失败，请稍后重试');
  } finally {
    resetCookieLoading.value = false;
  }
};

const formLoading = ref(false);

async function submit() {
  if (loading.value || formLoading.value) return;
  const key = activeAccountKey.value;
  formLoading.value = true;
  try {
    await nextTick();
    const current = accountForms.get(key);
    if (!current || key !== activeAccountKey.value) {
      message.error('账号表单尚未就绪，请重新选择账号后保存');
      return;
    }
    await current.validateFields();
    if (key !== activeAccountKey.value || current !== accountForms.get(key)) {
      message.warning('账号表单已切换，请确认配置后重新保存');
      return;
    }
    const payload = JSON.parse(JSON.stringify(form));
    const response = await useApiStore().UpdateConfig(payload);
    if (response.code !== 0) throw new Error(response.message || '保存失败');
    drafts.delete(activeAccountKey.value);
    const savedId = response.data?.id || (!form._isNew ? form.id : undefined);
    if (form._isNew) activeAccountKey.value = '';
    await GetRecords(savedId, true);
    message.success('保存成功，同步任务将在5-10秒后重新启动...');
  } catch (error: any) {
    if (error?.errorFields) {
      const first = error.errorFields[0];
      message.error(first?.errors?.[0] || '表单校验未通过，请检查输入后重新保存');
      if (first?.name) accountForms.get(key)?.scrollToField(first.name);
    } else {
      message.error(error?.message || '保存失败，请检查网络后重试', 8);
    }
  } finally { formLoading.value = false; }
}


import { Modal } from 'ant-design-vue';

const deleted = (id: string) => {
  Modal.confirm({
    title: '确认删除',
    content: '确定要删除这条记录吗？此操作不可撤销。',
    okText: '确认',
    cancelText: '取消',
    onOk: async () => {
      loading.value = true;
      try {
        const res = await useApiStore().deleteCookie(id);
        if (res.code !== 0) throw new Error(res.message || '删除失败');
        drafts.delete(id);
        loading.value = false;
        await GetRecords(undefined, true);
      } catch (error: any) {
        message.error(error?.message || '删除失败，请稍后重试');
      } finally { loading.value = false; }
    },
    onCancel: () => {
      console.log('已取消删除');
    },
  });
};

const switchSyncStatus = (record: DataItem) => {
  const statusText = record.status === 1 ? '开启' : '停止';
  const title = `确认${statusText}同步`;
  const content = `确定要${statusText}【${record.userName || '该'}】Cookie的同步任务吗？`;

  Modal.confirm({
    title,
    content,
    okText: '确认',
    cancelText: '取消',
    onOk: () => {
      loading.value = true;
      useApiStore()
        .SwitchCookieStatus({
          id: record.id,
          status: record.status,
        })
        .then((res) => {
          loading.value = false;
          if (res.code === 0) {
            if (activeAccountKey.value === record.id) form.status = record.status;
            message.success(`${statusText}同步成功`);
            GetRecords();
          } else {
            message.error(`${statusText}同步失败：${res.message || '未知错误'}`);
            record.status = record.status === 1 ? 0 : 1;
          }
        })
        .catch((err) => {
          loading.value = false;
          console.error('切换同步状态失败：', err);
          message.error('切换同步状态失败，请稍后重试');
          record.status = record.status === 1 ? 0 : 1;
        });
    },
    onCancel: () => {
      console.log(`已取消${statusText}同步`);
      record.status = record.status === 1 ? 0 : 1;
    },
  });
};
function toggleActiveSync() {
  const record = activeAccount.value;
  if (!record) return;
  record.status = record.status === 1 ? 0 : 1;
  switchSyncStatus(record);
}
const StatusDict = {
  0: '同步已停止',
  1: '同步已开启',
};


const addRow = () => {
  if (!form.upSecUserIdsJson) {
    form.upSecUserIdsJson = [];
  }
  form.upSecUserIdsJson.push({ uper: '', uid: '', syncAll: false });
};
const removeRow = (index: number) => {
  if (form.upSecUserIdsJson) {
    form.upSecUserIdsJson.splice(index, 1);
  }
};
onMounted(() => {
  GetRecords();
});

const showDrawer = ref(false);
type DrawerType = 'collect' | 'mix' | 'series';

const cookieId = ref('');
const cateType = ref(5);

const drawerType = ref<DrawerType>('collect');
const drawerScrollRef = ref<HTMLDivElement | null>(null);
const drawerDataList = ref<DrawerItem[]>([]);
let drawerSession = 0;
let collectRequestId = 0;
const collectDrafts = new Map<string, DrawerItem>();
const collectColumns = [
  { title: '名称', dataIndex: 'name', ellipsis: true },
  { title: '保存文件夹', key: 'folder', width: 190 },
  { title: '视频数', dataIndex: 'total', width: 60, align: 'center' as const },
  { title: '同步', key: 'sync', width: 60, align: 'center' as const },
  { title: '自动导出音频', key: 'audio', width: 110, align: 'center' as const },
];
function rememberCollectPage() {
  drawerDataList.value.forEach(item => collectDrafts.set(item.id, { ...item }));
}
async function loadCollectPage() {
  const requestId = ++collectRequestId;
  const session = drawerSession;
  const page = drawerPagination.current;
  drawerPagination.loading = true;
  drawerDataList.value = [];
  try {
    const result = await useApiStore().CatePageList({ cookieId: cookieId.value, cateType: 5, pageIndex: page, pageSize: drawerPagination.pageSize });
    if (session !== drawerSession || requestId !== collectRequestId) return;
    if (result.code !== 0) throw new Error(result.message || '加载收藏夹失败');
    drawerPagination.total = Number(result.data.total) || 0;
    drawerDataList.value = (result.data.data || []).map((item: DrawerItem) =>
      collectDrafts.get(item.id) || { ...item, autoExportAudio: item.autoExportAudio === true });
  } catch (error: any) {
    if (session === drawerSession && requestId === collectRequestId) message.error(error?.message || '加载收藏夹失败');
  } finally {
    if (session === drawerSession && requestId === collectRequestId) drawerPagination.loading = false;
  }
}
function changeCollectPage(page: number, pageSize: number) {
  rememberCollectPage();
  drawerPagination.current = pageSize === drawerPagination.pageSize ? page : 1;
  drawerPagination.pageSize = pageSize;
  void loadCollectPage();
}
const drawerPagination = reactive({
  current: 1,
  pageSize: 13,
  total: 0,
  loading: false,
  hasMore: true,
});

interface DrawerItem {
  id: string;
  name: string;
  saveFolder: string;
  sync: boolean;
  autoExportAudio: boolean;
  coverUrl: string;
  cookieId: string;
  xId: string;
  total: number;
}

const openCollectFolderSetModal = () => {
  drawerType.value = 'collect';
  cateType.value = 5;
  openCommonDrawer();
};

const openMixDownSetModal = () => {
  drawerType.value = 'mix';
  cateType.value = 6;
  openCommonDrawer();
};

const openSeriesDownSetModal = () => {
  drawerType.value = 'series';
  cateType.value = 7;
  openCommonDrawer();
};

const openCommonDrawer = () => {
  drawerSession++;
  collectRequestId++;
  collectDrafts.clear();
  drawerDataList.value = [];
  drawerPagination.loading = false;
  drawerPagination.current = 1;
  drawerPagination.pageSize = drawerType.value === 'collect' ? 13 : 10;
  drawerPagination.total = 0;
  drawerPagination.hasMore = true;
  showDrawer.value = true;

  nextTick()
    .then(() => {
      if (drawerType.value === 'collect') void loadCollectPage();
      else { loadDrawerData(); bindDrawerScrollEvent(); }
    })
    .catch(() => {});
};

const bindDrawerScrollEvent = () => {
  if (!showDrawer.value || drawerType.value === 'collect') return;
  const scrollContainer = drawerScrollRef.value;
  if (!scrollContainer) {
    setTimeout(() => {
      bindDrawerScrollEvent();
    }, 100);
    return;
  }

  scrollContainer.removeEventListener('scroll', handleDrawerScroll);
  scrollContainer.addEventListener('scroll', handleDrawerScroll);

  setTimeout(() => {
    handleDrawerScroll();
  }, 200);
};

const debounce = (func: Function, delay = 100) => {
  let timeoutId: any;
  return (...args: any[]) => {
    clearTimeout(timeoutId);
    timeoutId = setTimeout(() => func.apply(this, args), delay);
  };
};

const handleDrawerScroll = debounce(() => {
  if (!showDrawer.value || drawerType.value === 'collect') return;
  const scrollContainer = drawerScrollRef.value;
  if (!scrollContainer) return;
  if (drawerPagination.loading || !drawerPagination.hasMore) return;

  const { scrollTop, scrollHeight, clientHeight } = scrollContainer;
  const isBottom = scrollTop + clientHeight + 50 >= scrollHeight;

  if (isBottom) {
    console.log('✅ 触底加载触发');
    drawerPagination.current += 1;
    loadDrawerData();
  }
}, 100);

const loadDrawerData = () => {
  if (drawerPagination.loading || !drawerPagination.hasMore) {
    console.log('🚫 阻止重复加载');
    return;
  }

  drawerPagination.loading = true;
  const session = drawerSession;
  useApiStore()
    .CatePageList({
      cookieId: cookieId.value,
      cateType: cateType.value,
      pageIndex: drawerPagination.current,
      pageSize: drawerPagination.pageSize,
    })
    .then((res) => {
      if (session !== drawerSession) return;
      if (res.code === 0) {
        const newData = (res.data.data || []).map((item: DrawerItem) => ({ ...item, autoExportAudio: item.autoExportAudio === true }));
        drawerDataList.value = [...drawerDataList.value, ...newData];

        drawerPagination.total = res.data.total || 0;
        drawerPagination.hasMore = drawerDataList.value.length < drawerPagination.total;

        setTimeout(() => {
          handleDrawerScroll();
        }, 100);
      } else {
        message.error(res.message || '加载失败');
      }
    })
    .catch(() => {
      if (session === drawerSession) message.error('网络异常，加载失败');
    })
    .finally(() => {
      if (session === drawerSession) drawerPagination.loading = false;
    });
};

const getDrawerTypeName = () => {
  switch (drawerType.value) {
    case 'collect':
      return '自定义收藏夹';
    case 'mix':
      return '合集';
    case 'series':
      return '短剧';
    default:
      return '';
  }
};

const toggleDrawerItemSync = (item: DrawerItem, index: number) => {
  if (drawerDataList.value[index]) {
    drawerDataList.value[index].sync = !item.sync;
    console.log(`切换${getDrawerTypeName()}【${item.name}】的同步状态为：${!item.sync}`);
  }
};

const closeDrawer = () => {
  drawerSession++;
  collectRequestId++;
  showDrawer.value = false;
  drawerPagination.loading = false;
  const scrollContainer = drawerScrollRef.value;
  if (scrollContainer) {
    scrollContainer.removeEventListener('scroll', handleDrawerScroll);
  }
};

const saveDrawerData = () => {
  if (drawerPagination.loading) return;
  if (drawerType.value === 'collect') rememberCollectPage();
  const data = drawerType.value === 'collect' ? [...collectDrafts.values()] : drawerDataList.value;
  if (data.length === 0) {
    message.info('暂无需要保存的配置数据');
    return;
  }
  drawerPagination.loading = true;
  const session = drawerSession;
  useApiStore()
    .BatchSaveCate(data)
    .then((res) => {
      if (session !== drawerSession) return;
      if (res.code === 0) {
        closeDrawer();
        message.success('保存成功');
      } else {
        message.error(res.message);
      }
    })
    .catch((error: any) => { if (session === drawerSession) message.error(error?.message || '保存失败，请重试'); })
    .finally(() => { if (session === drawerSession) drawerPagination.loading = false; });
};

</script>

<template>
  <div class="account-tabs-page" v-bind="$attrs">
    <a-spin :spinning="loading">
      <a-tabs :active-key="activeAccountKey" class="account-tabs" @change="(key) => selectAccount(String(key))" :destroy-inactive-tab-pane="true">
        <template #rightExtra>
          <div class="account-heading-actions">
            <a-button :loading="loading" :disabled="formLoading || resetCookieLoading || showCookieEditor" @click="() => GetRecords()"><SearchOutlined />刷新</a-button>
            <a-button type="primary" :disabled="loading || formLoading || resetCookieLoading || showCookieEditor" @click="addNew"><PlusOutlined />新增账号</a-button>
          </div>
        </template>
        <a-tab-pane v-for="tab in accountTabs" :key="tab.key" :tab="tab.label" :disabled="loading || formLoading || resetCookieLoading || showQrLogin || showCookiePreview || showCookieEditor">
          <section v-if="activeAccountKey === tab.key" class="account-config-panel">
            <div class="account-panel-heading">
              <div class="account-status">
                <a-tag :color="form._isNew ? 'default' : activeAccount?.statusMsg === '正常' ? 'success' : 'warning'">{{ form._isNew ? '待授权' : activeAccount?.statusMsg || '待校验' }}</a-tag>
                <span v-if="!form._isNew">{{ StatusDict[activeAccount?.status || 0] }}</span>
                <span v-else>填写 Cookie 和保存路径后保存</span>
              </div>
              <div v-if="activeAccount" class="account-panel-actions">
                <a-button v-if="qrLoginAvailable" :disabled="loading || formLoading || resetCookieLoading" @click="startQrLoginForRecord(activeAccount)"><QrcodeOutlined />扫码更新</a-button>
                <a-button :disabled="loading || formLoading || resetCookieLoading" @click="toggleActiveSync"><StopOutlined />{{ activeAccount.status === 1 ? '停止' : '开启' }}</a-button>
                <a-button danger :disabled="loading || formLoading || resetCookieLoading" @click="deleted(activeAccount.id || '')"><DeleteOutlined />删除账号</a-button>
              </div>
            </div>
    <a-form :ref="instance => setFormModel(tab.key, instance)" class="account-config-form" :model="form" :label-col="{ xs: { span: 24 }, sm: { span: 5 }, lg: { span: 3 } }" :wrapper-col="{ xs: { span: 24 }, sm: { span: 19 }, lg: { span: 21 } }">
      <a-form-item label="Cookie名称" required name="userName" :rules="[{ required: true, whitespace: true, message: '请填写 Cookie 名称' }]">
        <a-input v-model:value="form.userName" />
      </a-form-item>
      <a-form-item label="id" required name="id" v-show="false">
        <a-input v-model:value="form.id" />
      </a-form-item>
      <a-form-item label="Cookie值" name="cookies">
        <div class="cookie-input-wrapper">
          <a-input v-model:value="form.cookies" class="cookie-inline-input" placeholder="请输入 Cookie" />
          <a-button type="text" size="small" class="cookie-expand-btn" @click="openCookieEditor" title="展开编辑 Cookie" aria-label="展开编辑 Cookie"><ExpandOutlined /></a-button>
        </div>
      </a-form-item>

      <a-form-item label="我的secUserId" name="secUserId">
        <div style="display: flex; align-items: center; gap: 6px;">
          <a-input v-model:value="form.secUserId" style="flex: 1;" placeholder="" />
          <a-tooltip title="如果要同步“我喜欢”的视频和关注列表时，必填！！！">
            <ExclamationCircleOutlined style="color: #faad14;font-size: 16px;" />
          </a-tooltip>
        </div>
      </a-form-item>

      <a-form-item v-if="unifiedRootEnabled" label="统一下载根">
        <a-alert type="info" show-icon>
          <template #message>
            已启用统一下载根（{{ unifiedRootPath }}）：收藏、喜欢、关注三类新下载统一按「系统配置 > 存储位置」里的目录结构保存到该根下，本页下方这三个目录暂不生效；合集、短剧仍按各自目录。
          </template>
          <template #description>
            <a-button type="link" size="small" style="padding-left: 0" @click="goUnifiedRootSetting">前往系统配置 > 存储位置 修改统一根</a-button>
          </template>
        </a-alert>
      </a-form-item>

      <a-form-item label="下载收藏视频" name="downCollect">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.downCollect" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-show="form.downCollect">
              <a-form-item name="savePath" noStyle>
                <a-input v-model:value="form.savePath" :disabled="unifiedRootEnabled" placeholder='请输入容器路径' class="form-item-div-input" />
              </a-form-item>
            </a-form-item-rest>
          </div>
          <a-alert message="开启后自动下载默认收藏夹视频，记得填写映射路径（容器内部路径）" type="info" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item v-if="form.savePath && form.savePath.length>0" label="自定义收藏夹" name="useCollectFolder">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.useCollectFolder" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-if="form.useCollectFolder">
              <a-input v-model:value="form.savePath" :readonly="form.useCollectFolder&&form.downCollect" :disabled="unifiedRootEnabled" placeholder="" class="form-item-div-input" />
              <a-button @click="openCollectFolderSetModal" shape="circle" type="dashed" style="margin-left:5px;" v-if="form.useCollectFolder" :disabled="form._isNew || formLoading" title="配置收藏夹（需先保存账号）">
                <star-outlined />
              </a-button>
            </a-form-item-rest>
          </div>
          <a-alert message="可与默认收藏同步同时开启，优先同步已启用的自定义收藏夹，再补充默认收藏；重复视频优先保存在自定义收藏夹目录" :type="form.useCollectFolder?'error':'info'" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item label="下载喜欢视频" name="downFavorite">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.downFavorite" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-show="form.downFavorite">
              <a-form-item name="favSavePath" noStyle>
                <a-input v-model:value="form.favSavePath" :disabled="unifiedRootEnabled" placeholder='请输入容器路径' class="form-item-div-input" />
              </a-form-item>
              <a-button shape="circle" @click="()=>{message.success('别点了，这只是为了好看的😄')}" type="dashed" style="margin-left:5px;">
                <like-outlined />
              </a-button>
            </a-form-item-rest>
          </div>
          <a-alert message="开启后自动下载喜欢（点赞）的视频，记得填写映射路径（容器内部路径）" type="info" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item label="下载关注视频" name="downFollowd">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.downFollowd" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-show="form.downFollowd">
              <a-form-item name="upSavePath" noStyle>
                <a-input v-model:value="form.upSavePath" :disabled="unifiedRootEnabled" placeholder='请输入容器路径' class="form-item-div-input" />
              </a-form-item>
              <a-button shape="circle" @click="()=>{message.success('别点了，这只是为了好看的😄')}" type="dashed" style="margin-left:5px;">
                <heart-outlined />
              </a-button>
            </a-form-item-rest>
          </div>
          <a-alert message="开启后自动下载关注的博主视频，记得填写映射路径（容器内部路径）" type="info" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item label="下载合集视频" name="downMix">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.downMix" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-if="form.downMix">
              <a-form-item name="mixPath" noStyle>
                <a-input v-model:value="form.mixPath" class="form-item-div-input" placeholder='默认使用收藏夹路径' />
              </a-form-item>
              <a-button @click="openMixDownSetModal" shape="circle" type="dashed" style="margin-left:5px;" :disabled="form._isNew || formLoading" title="配置合集（需先保存账号）">
                <gift-outlined />
              </a-button>
            </a-form-item-rest>
          </div>
          <a-alert message="需在合集配置中开启同步；路径留空沿用收藏目录，自定义路径需映射。付费视频无法播放。" :type="form.downMix?'error':'info'" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item label="下载短剧视频" name="downSeries">
        <div style="display: flex; align-items: center; gap: 12px;">
          <div class="form-item-div">
            <a-switch v-model:checked="form.downSeries" :checked-value="true" :un-checked-value="false" size="default" />
            <a-form-item-rest v-if="form.downSeries">
              <a-form-item name="seriesPath" noStyle>
                <a-input v-model:value="form.seriesPath" placeholder='默认使用收藏夹路径' class="form-item-div-input" />
              </a-form-item>
              <a-button @click="openSeriesDownSetModal" shape="circle" type="dashed" style="margin-left:5px;" :disabled="form._isNew || formLoading" title="配置短剧（需先保存账号）">
                <fire-outlined />
              </a-button>
            </a-form-item-rest>
          </div>
          <a-alert message="需在短剧配置中开启同步；路径留空沿用收藏目录，自定义路径需映射。付费视频无法播放。" :type="form.downSeries?'error':'info'" size="small" style="flex: 1; margin-bottom: 0;" />
        </div>
      </a-form-item>

      <a-form-item label="任务同步状态" name="status">
        <div style="display: flex; align-items: center; gap: 8px;">
          <a-switch v-model:checked="form.status" :checked-value="1" :un-checked-value="0" size="default" />
          <span>{{ form.status === 1 ? '' : '' }}</span>
        </div>
      </a-form-item>
    </a-form>
            <div class="account-form-actions">
              <a-button :disabled="loading || formLoading || resetCookieLoading" @click="cancel">重置修改</a-button>
              <a-button type="primary" :loading="formLoading" :disabled="loading || resetCookieLoading" @click="submit">保存配置</a-button>
            </div>
          </section>
        </a-tab-pane>
      </a-tabs>
    </a-spin>
  </div>

  <QrLoginModal v-if="qrLoginAvailable" v-model:visible="showQrLogin" @success="onQrLoginSuccess" />

  <a-modal v-model:visible="showCookieEditor" title="编辑 Cookie" width="100%" wrap-class-name="cookie-editor-fullscreen" ok-text="确定" cancel-text="取消" @ok="applyCookieEditor" :after-close="() => { cookieEditorDraft = ''; }">
    <a-textarea v-model:value="cookieEditorDraft" class="cookie-expanded-editor" placeholder="在这里粘贴或编辑完整 Cookie" :spellcheck="false" />
  </a-modal>

  <a-modal v-model:visible="showCookiePreview" title="确认更新 Cookie" ok-text="确认更新" cancel-text="取消" :confirm-loading="resetCookieLoading" :closable="!resetCookieLoading" :mask-closable="!resetCookieLoading" @ok="confirmFastResetCookie" @cancel="clearCookiePreview">
    <p>将用扫码获取的 Cookie 覆盖账号「{{ pendingCookieRecord?.userName || '未命名' }}」当前 Cookie。</p>
    <a-alert message="请确认这是要更新的账号。确认后会先校验 Cookie，再写入该账号。" type="warning" show-icon />
    <a-textarea class="cookie-preview" :value="pendingQrResult?.cookie || ''" :rows="8" readonly />
  </a-modal>

  <a-drawer :title="getDrawerTypeName()+'配置'" v-model:visible="showDrawer" placement="right" :width="drawerType === 'collect' ? 'min(100vw, 666px)' : '50vw'" :z-index="10010" :mask-z-index="10009" @close="closeDrawer" class="common-drawer" :class="{ 'collect-list-drawer': drawerType === 'collect' }">
    <template #extra>
      <a-button type="primary" :loading="drawerPagination.loading" @click="saveDrawerData" class="drawer-save-btn">
        <template #icon>
          <SaveOutlined />
        </template>
        保存
      </a-button>
    </template>

    <template v-if="drawerType === 'collect'" #footer>
      <div class="collect-folder-pagination">
        <a-pagination :current="drawerPagination.current" :page-size="drawerPagination.pageSize" :total="drawerPagination.total" :disabled="drawerPagination.loading" :page-size-options="['13', '20', '50', '100']" show-size-changer :show-total="(total) => `共 ${total} 条`" @change="changeCollectPage" />
      </div>
    </template>
    <a-table v-if="drawerType === 'collect'" class="collect-folder-table" size="small" bordered row-key="id" :columns="collectColumns" :data-source="drawerDataList" :pagination="false" :loading="drawerPagination.loading" table-layout="fixed" :scroll="{ x: 600 }">
      <template #bodyCell="{ column, record }">
        <a-input v-if="column.key === 'folder'" v-model:value="record.saveFolder" class="collect-folder-input" placeholder="默认用名称作文件夹" />
        <a-switch v-else-if="column.key === 'sync'" v-model:checked="record.sync" size="small" />
        <a-checkbox v-else-if="column.key === 'audio'" v-model:checked="record.autoExportAudio" aria-label="自动导出音频" />
      </template>
      <template #emptyText>暂无收藏夹</template>
    </a-table>
    <div v-else ref="drawerScrollRef" class="drawer-scroll-container">
      <div v-if="drawerPagination.loading && drawerDataList.length === 0" class="drawer-loading">
        <Spin size="large" />
      </div>

      <a-card v-else :bordered="false" class="drawer-card-container grid-container">
        <a-card-grid v-for="(item, index) in drawerDataList" :key="item.id" class="drawer-card-grid">
          <div class="grid-cover vertical-cover">
            <a-image :preview="false" :src="item.coverUrl" fit="cover" />
          </div>

          <div class="grid-item horizontal-item name">
            <label class="drawer-label">名称：</label>
            <span>{{ item.name || '未命名' }}</span>
          </div>

          <div class="grid-item horizontal-item save-folder">
            <label class="drawer-label">保存：</label>
            <a-input v-model:value="item.saveFolder" size="small" placeholder="默认用名称作文件夹" class="save-path-input" />
          </div>
          <div class="grid-item horizontal-item name">
            <label class="drawer-label">集数：</label>
            <span>{{ item.total || '0' }}</span>
          </div>

          <div class="grid-item horizontal-item sync-switch">
            <label class="drawer-label">同步：</label>
            <a-switch :checked="item.sync" @change="() => toggleDrawerItemSync(item, index)" size="small" />
          </div>
        </a-card-grid>
      </a-card>

      <div v-if="!drawerPagination.hasMore && drawerDataList.length > 0" class="no-more-data">
      </div>

      <div v-if="drawerPagination.loading && drawerDataList.length > 0" class="loading-more">
        <Spin size="small" />
        <span>加载中...</span>
      </div>
    </div>
  </a-drawer>


</template>

<style scoped lang="less">
.collect-folder-table { padding: 0; }
.collect-folder-table :deep(.ant-table-thead > tr > th),
.collect-folder-table :deep(.ant-table-tbody > tr:not(.ant-table-measure-row) > td) { padding: 6px 10px; }
.collect-folder-table :deep(.ant-table-measure-row > td) { height: 0 !important; padding: 0 !important; border: 0 !important; line-height: 0 !important; }
.collect-folder-table :deep(.collect-folder-input) { width: 100%; height: 34px; padding: 5px 10px; border-radius: 6px; }
.collect-folder-pagination { display: flex; justify-content: flex-end; padding: 4px 0; }
.account-tabs-page { padding: 4px 0 16px; }
.account-panel-heading {
  display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap;
}
.account-heading-actions, .account-panel-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.account-heading-actions { flex-wrap: nowrap; padding: 0 21px 0 16px; }
.account-panel-actions { justify-content: flex-end; margin-left: auto; }
.account-heading-actions :deep(.ant-btn),
.account-panel-actions :deep(.ant-btn) { width: 112px; flex: 0 0 112px; height: 32px; padding: 0 12px; }
.account-tabs :deep(.ant-tabs-nav) { margin-bottom: 0; }
.account-tabs :deep(.ant-tabs-tab) { padding: 12px 18px; }
.account-tabs :deep(.ant-tabs-tab-active .ant-tabs-tab-btn) { color: #7c3aed; }
.account-tabs :deep(.ant-tabs-ink-bar) { background: #7c3aed; }
.account-config-panel { padding: 12px 20px 20px; border: 1px solid #e8edf3; border-radius: 0 12px 12px; background: #fff; }
.account-panel-heading { padding-bottom: 8px; margin-bottom: 12px; border-bottom: 1px solid #edf0f5; }
.account-status { display: flex; align-items: center; gap: 8px; color: #929baa; font-size: 12px; }
.account-config-form :deep(.ant-form-item) { margin-bottom: 8px; }
.account-config-form :deep(.ant-form-item-control-input-content > div) { flex-wrap: wrap; }
.account-config-form :deep(.ant-alert) { min-width: 220px; padding: 5px 12px; line-height: 1.5; text-align: left; justify-content: flex-start; }
.account-config-form :deep(.ant-alert-message),
.account-config-form :deep(.ant-alert-description) { text-align: left; }
.cookie-input-wrapper { position: relative; width: 100%; }
.cookie-inline-input { padding-right: 36px; }
.cookie-expand-btn { position: absolute; right: 4px; bottom: 3px; width: 26px; padding: 0; color: #7c3aed; }
.cookie-expanded-editor { font-family: Consolas, 'Cascadia Code', monospace; overflow-wrap: anywhere; }
.account-config-form .form-item-div { flex: 0 0 auto; width: 330px; max-width: 100%; padding: 3px 8px; }
.account-form-actions { display: flex; justify-content: flex-end; gap: 10px; padding-top: 18px; border-top: 1px solid #edf0f5; }
.account-heading-actions :deep(.ant-btn-primary), .account-form-actions :deep(.ant-btn-primary) { background: #7c3aed; border-color: #7c3aed; }
:global(html.dark-mode) .account-config-panel { background: #1b1b31; border-color: #34364c; }
:global(html.dark-mode) .account-panel-heading,
:global(html.dark-mode) .account-form-actions { border-color: #34364c; }
@media (max-width: 760px) {
  .account-config-panel { padding: 14px; }
  .account-panel-actions { width: 100%; }
  .account-config-form .form-item-div { width: 100%; }
}
.ant-form-item {
  margin-bottom: 10px;
}
.form-item-div {
  width: 300px;
}
.form-item-div-input {
  width: 180px;
  margin-left: 10px;
}
.cookie-preview {
  margin-top: 16px;
  font-family: monospace;
  word-break: break-all;
}

:deep(.ant-input-textarea-input) {
  overflow-y: auto;
  scrollbar-width: thin;
  scrollbar-color: rgba(150, 150, 150, 0.2) transparent;
}
:deep(.ant-input-textarea-input)::-webkit-scrollbar {
  width: 6px;
  height: 6px;
}
:deep(.ant-input-textarea-input)::-webkit-scrollbar-track {
  background: transparent;
}
:deep(.ant-input-textarea-input)::-webkit-scrollbar-thumb {
  background: rgba(150, 150, 150, 0.2);
  border-radius: 3px;
}
:deep(.ant-input-textarea-input)::-webkit-scrollbar-thumb:hover {
  background: rgba(150, 150, 150, 0.4);
}
:deep(.ant-input-textarea-input)::-webkit-scrollbar-corner {
  background: transparent;
}

:deep(.ant-input-disabled) {
  background-color: #f5f5f5;
  color: #666;
}

.alert-wrapper {
  flex: 1;
  margin-bottom: 0 !important;
}

.drawer-card-container.grid-container {
  :deep(.ant-card-body) {
    padding: 16px;
    margin: 0;
  }
  display: flex;
  flex-wrap: wrap;
  gap: 20px;
  box-sizing: border-box;
  justify-content: flex-start;
  min-height: 200px;
  padding-left: 5px;
}

.drawer-card-container.grid-container:has(:only-child) :deep(.drawer-card-grid) {
  width: calc(33.333% - 10.333px) !important;
  min-width: 200px;
}

:deep(.drawer-card-grid) {
  width: calc(33.333% - 10.333px) !important;
  min-width: 200px;
  margin: 5px !important;
  border-radius: 12px !important;
  padding: 16px !important;
  box-sizing: border-box;
  border: 1px solid #f0f0f0;
  display: flex;
  flex-direction: column;
  gap: 12px;
}

:deep(.drawer-card-grid .grid-cover.vertical-cover) {
  width: 100% !important;
  padding: 4px;
  box-sizing: border-box;
  border-radius: 8px;
  overflow: hidden;
}

:deep(.drawer-card-grid .vertical-cover .ant-image) {
  width: 100% !important;
  height: auto !important;
  display: block;
}
:deep(.drawer-card-grid .vertical-cover .ant-image-img) {
  width: 100% !important;
  height: 100% !important;
  object-fit: cover !important;
}

:deep(.drawer-card-grid .grid-item.horizontal-item) {
  width: 100% !important;
  display: flex;
  align-items: center;
  margin: 0 !important;
  padding: 4px 0;
}

:deep(.drawer-label) {
  flex-shrink: 0;
  font-size: 12px;
  color: rgba(0, 0, 0, 0.6);
}

:deep(.drawer-card-grid .horizontal-item > span) {
  flex: 1;
  font-size: 12px;
  color: rgba(0, 0, 0, 0.88);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
:deep(.drawer-card-grid .auto-export-audio-checkbox) {
  display: inline-flex;
  align-items: center;
  width: auto;
  max-width: 100%;
  gap: 6px;
  margin: 0;
  font-size: 12px;
}
:deep(.drawer-card-grid .auto-export-audio-checkbox > span) {
  flex: none;
  white-space: nowrap;
  overflow: visible;
  text-overflow: clip;
}
:deep(.drawer-card-grid .auto-export-audio-checkbox > span:last-child) {
  padding: 0;
}
:deep(.drawer-card-grid .horizontal-item .save-path-input) {
  flex: 1;
  width: 100% !important;
  font-size: 12px;
}

:deep(.drawer-card-grid .sync-switch) {
  justify-content: space-between;
}

@media (max-width: 768px) {
  :deep(.drawer-card-grid) {
    width: calc(50% - 10px) !important;
    min-width: 180px;
  }

  .drawer-card-container.grid-container:has(:only-child) :deep(.drawer-card-grid) {
    width: calc(50% - 10px) !important;
    min-width: 180px;
  }
}
@media (max-width: 480px) {
  :deep(.drawer-card-grid) {
    width: 100% !important;
    min-width: 100%;
  }

  .drawer-card-container.grid-container:has(:only-child) :deep(.drawer-card-grid) {
    width: 100% !important;
    min-width: 100%;
  }
}

:global(html.dark-mode) .drawer-card-container.grid-container .drawer-card-grid {
  border-color: rgba(142, 140, 140, 0.1) !important;
  background-color: #1a1a2e !important;
  box-shadow: 0 6px 16px rgba(0, 20, 60, 0.4), 0 2px 6px rgba(100, 120, 255, 0.2),
    inset 0 1px 0 rgba(255, 255, 255, 0.05) !important;
  transition: all 0.3s ease-in-out !important;
}

:global(html.dark-mode) .drawer-card-container.grid-container .drawer-card-grid:hover {
  box-shadow: 0 8px 24px rgba(0, 30, 80, 0.5), 0 4px 12px rgba(120, 140, 255, 0.35),
    inset 0 1px 0 rgba(255, 255, 255, 0.08) !important;
  transform: translateY(-2px) !important;
}

:global(html.dark-mode) .drawer-card-container.grid-container .drawer-card-grid .horizontal-item label {
  color: #ffffff !important;
}

:global(html.dark-mode) .drawer-card-container.grid-container .drawer-card-grid .horizontal-item span {
  color: rgba(255, 255, 255, 0.88) !important;
}

:global(html.dark-mode) .drawer-card-container.grid-container .drawer-card-grid .ant-input {
  background-color: #2f2f2f !important;
  border-color: #404040 !important;
  color: rgba(255, 255, 255, 0.88) !important;
}

/* ===== Cookie 授权页面：视觉美化覆盖 ===== */

/* 主表格容器 */
:deep(.ant-table-wrapper) {
  padding: 14px;
  border: 1px solid #e8edf3;
  border-radius: 16px;
  background: radial-gradient(circle at 100% 0, rgba(124, 58, 237, 0.055), transparent 28%), #ffffff;
  box-shadow: 0 6px 22px rgba(31, 45, 61, 0.055);
}

/* 顶部操作栏 */
:deep(.ant-table-title) {
  padding: 0 0 12px !important;
  border-bottom: 0 !important;
  background: transparent !important;
}

:deep(.ant-table-title > div) {
  gap: 8px;
  padding-right: 0 !important;
}

:deep(.ant-table-title .ant-btn) {
  height: 34px;
  padding: 0 14px;
  border-radius: 9px;
  font-size: 12px;
  font-weight: 600;
  box-shadow: none;
}

:deep(.ant-table-title .ant-btn-primary) {
  border-color: #7c3aed;
  background: #7c3aed;
}

:deep(.ant-table-title .ant-btn-primary:hover) {
  border-color: #6d28d9;
  background: #6d28d9;
}

/* 表格外观 */
:deep(.ant-table) {
  overflow: hidden;
  border: 1px solid #e8edf3;
  border-radius: 12px;
  background: #ffffff;
}

:deep(.ant-table-container) {
  border-radius: 12px;
}

:deep(.ant-table-thead > tr > th) {
  height: 42px;
  padding: 8px 10px !important;
  color: #53606d;
  border-bottom: 1px solid #e8edf3 !important;
  background: #f7f9fb !important;
  font-size: 12px;
  font-weight: 700;
  white-space: nowrap;
}

:deep(.ant-table-tbody > tr > td) {
  padding: 9px 10px !important;
  color: #4a5561;
  border-bottom: 1px solid #eef1f4 !important;
  background: #ffffff;
  font-size: 12px;
  line-height: 1.45;
  vertical-align: middle;
}

:deep(.ant-table-tbody > tr:hover > td) {
  background: #faf8ff !important;
}

:deep(.ant-table-tbody > tr:last-child > td) {
  border-bottom: 0 !important;
}

/* 路径字段单行省略，避免一行过高 */
:deep(.ant-table-tbody .text-subtext) {
  max-width: 100%;
  overflow: hidden;
  color: #596572;
  white-space: nowrap;
  text-overflow: ellipsis;
}

/* 状态区 */
:deep(.ant-table-tbody .ant-switch-checked) {
  background: #22a45a !important;
}

:deep(.ant-table-tbody .ant-switch) {
  min-width: 38px;
}

/* 操作按钮 */
:deep(.ant-table-tbody .ant-btn-link) {
  height: 28px;
  padding: 0 7px;
  border-radius: 7px;
  font-size: 12px;
}

:deep(.ant-table-tbody .ant-btn-link:not(.ant-btn-dangerous)) {
  color: #7c3aed;
}

:deep(.ant-table-tbody .ant-btn-link:not(.ant-btn-dangerous):hover) {
  color: #6d28d9;
  background: rgba(124, 58, 237, 0.08);
}

:deep(.ant-table-tbody .ant-btn-dangerous:hover) {
  background: rgba(255, 77, 79, 0.08);
}

/* 空状态 */
:deep(.ant-empty) {
  margin: 42px 0;
}

:deep(.ant-empty-description) {
  color: #8c96a1;
}

/* 编辑弹窗内表单 */
:deep(.full-modal .ant-form-item) {
  margin-bottom: 12px;
}

:deep(.full-modal .ant-form-item-label > label) {
  color: #566270;
  font-size: 12px;
  font-weight: 600;
}

:deep(.full-modal .ant-input),
:deep(.full-modal .ant-input-affix-wrapper),
:deep(.full-modal .ant-input-textarea) {
  border-color: #dfe5ec;
  border-radius: 8px;
  background: #fafbfc;
  box-shadow: none;
}

:deep(.full-modal .ant-input:hover),
:deep(.full-modal .ant-input-affix-wrapper:hover) {
  border-color: #aeb8c5;
}

:deep(.full-modal .ant-input:focus),
:deep(.full-modal .ant-input-focused),
:deep(.full-modal .ant-input-affix-wrapper-focused) {
  border-color: #7c3aed;
  box-shadow: 0 0 0 2px rgba(124, 58, 237, 0.09);
}

/* 弹窗里的开关和路径区域 */
.form-item-div {
  width: 320px;
  min-height: 34px;
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 5px 8px;
  border: 1px solid #e5e9ee;
  border-radius: 9px;
  background: #f8fafb;
  box-sizing: border-box;
}

.form-item-div-input {
  width: 220px;
  margin-left: 0;
}

:deep(.full-modal .ant-switch-checked) {
  background: #22a45a !important;
}

/* 提示框轻量化 */
:deep(.full-modal .ant-alert) {
  min-height: 34px;
  padding: 7px 10px !important;
  border-radius: 9px !important;
  font-size: 11px !important;
  line-height: 1.45;
}

:deep(.full-modal .ant-alert-info) {
  border-color: #d7e9fa !important;
  background: #f4f9fe !important;
}

:deep(.full-modal .ant-alert-error) {
  border-color: #ffd7d9 !important;
  background: #fff7f7 !important;
}

/* 抽屉卡片 */
.drawer-card-container.grid-container {
  gap: 12px;
  padding: 4px !important;
  background: transparent;
}

:deep(.drawer-card-grid) {
  width: calc(33.333% - 8px) !important;
  min-width: 210px;
  margin: 0 !important;
  padding: 13px !important;
  gap: 8px;
  overflow: hidden;
  border: 1px solid #e6ebf0 !important;
  border-radius: 13px !important;
  background: linear-gradient(180deg, #ffffff 0%, #fbfcfd 100%);
  box-shadow: 0 4px 14px rgba(31, 45, 61, 0.045);
  transition: transform 0.2s ease, border-color 0.2s ease, box-shadow 0.2s ease;
}

:deep(.drawer-card-grid:hover) {
  transform: translateY(-1px);
  border-color: rgba(124, 58, 237, 0.25) !important;
  box-shadow: 0 8px 20px rgba(31, 45, 61, 0.075);
}

:deep(.drawer-card-grid .grid-cover.vertical-cover) {
  padding: 0;
  border-radius: 9px;
  background: #f3f5f7;
}

:deep(.drawer-card-grid .vertical-cover .ant-image-img) {
  max-height: 210px;
  border-radius: 9px;
}

:deep(.drawer-card-grid .grid-item.horizontal-item) {
  min-height: 28px;
  padding: 2px 0;
}

:deep(.drawer-label) {
  width: 42px;
  color: #7a8591;
  font-size: 11px;
  font-weight: 600;
}

:deep(.drawer-card-grid .horizontal-item span) {
  color: #414d59;
  font-size: 12px;
}

:deep(.drawer-card-grid .save-path-input) {
  height: 30px;
  border-color: #dfe5ec;
  border-radius: 7px;
  background: #fafbfc;
  box-shadow: none;
}

:deep(.drawer-card-grid .ant-switch-checked) {
  background: #22a45a !important;
}

/* 抽屉保存按钮 */
:deep(.drawer-save-btn) {
  height: 34px;
  padding: 0 14px;
  border: 0;
  border-radius: 9px;
  background: #7c3aed;
  box-shadow: none;
}

:deep(.drawer-save-btn:hover) {
  background: #6d28d9;
}

/* 暗色主题 */
:global(html.dark-mode) :deep(.ant-table-wrapper) {
  border-color: #303247;
  background: radial-gradient(circle at 100% 0, rgba(124, 58, 237, 0.11), transparent 28%), #17172b;
  box-shadow: none;
}

:global(html.dark-mode) :deep(.ant-table) {
  border-color: #303247;
  background: #1b1b31;
}

:global(html.dark-mode) :deep(.ant-table-thead > tr > th) {
  color: #bfc1cd;
  border-bottom-color: #303247 !important;
  background: #202037 !important;
}

:global(html.dark-mode) :deep(.ant-table-tbody > tr > td) {
  color: #d6d7df;
  border-bottom-color: #2d2f43 !important;
  background: #1b1b31;
}

:global(html.dark-mode) :deep(.ant-table-tbody > tr:hover > td) {
  background: #22223b !important;
}

:global(html.dark-mode) :deep(.ant-table-tbody .text-subtext) {
  color: #b8bac6;
}

:global(html.dark-mode) .form-item-div {
  border-color: #34364c;
  background: #202037;
}

:global(html.dark-mode) :deep(.full-modal .ant-input),
:global(html.dark-mode) :deep(.full-modal .ant-input-affix-wrapper),
:global(html.dark-mode) :deep(.drawer-card-grid .save-path-input) {
  color: #e8e9ef;
  border-color: #34364c;
  background: #202037;
}

:global(html.dark-mode) :deep(.full-modal .ant-alert-info) {
  color: #a9cfee;
  border-color: rgba(56, 139, 207, 0.28) !important;
  background: rgba(56, 139, 207, 0.09) !important;
}

:global(html.dark-mode) :deep(.full-modal .ant-alert-error) {
  color: #f0a5a8;
  border-color: rgba(255, 77, 79, 0.25) !important;
  background: rgba(255, 77, 79, 0.08) !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid) {
  border-color: #34364c !important;
  background: linear-gradient(180deg, #202037 0%, #1b1b31 100%) !important;
  box-shadow: none !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid:hover) {
  border-color: #50536d !important;
  box-shadow: none !important;
}

:global(html.dark-mode) :deep(.drawer-label) {
  color: #9ea1af;
}

:global(html.dark-mode) :deep(.drawer-card-grid .horizontal-item span) {
  color: #dcdee6;
}

/* 响应式 */
@media (max-width: 1100px) {
  :deep(.drawer-card-grid) {
    width: calc(50% - 6px) !important;
  }
}

@media (max-width: 768px) {
  :deep(.ant-table-wrapper) {
    padding: 9px;
    border-radius: 12px;
    overflow-x: auto;
  }

  :deep(.ant-table) {
    min-width: 980px;
  }

  :deep(.drawer-card-grid) {
    width: 100% !important;
    min-width: 100%;
  }

  .form-item-div {
    width: 100%;
  }

  .form-item-div-input {
    width: auto;
    min-width: 0;
    flex: 1;
  }
}

/* ===== Cookie 授权页面：暗色主题最终修复 ===== */

/*
 * 当前样式块是 scoped。
 * 使用 :global(html.dark-mode) 才能正确命中页面根节点的暗色 class。
 */
:global(html.dark-mode) :deep(.ant-table-wrapper) {
  border-color: #303247 !important;
  background: #17172b !important;
  box-shadow: none !important;
}

:global(html.dark-mode) :deep(.ant-table-title) {
  background: transparent !important;
}

:global(html.dark-mode) :deep(.ant-table) {
  color: #d8d9e2 !important;
  border-color: #303247 !important;
  background: #1b1b31 !important;
}

:global(html.dark-mode) :deep(.ant-table-container),
:global(html.dark-mode) :deep(.ant-table-content) {
  background: #1b1b31 !important;
}

:global(html.dark-mode) :deep(.ant-table-thead > tr > th) {
  color: #bfc1cd !important;
  border-bottom-color: #303247 !important;
  background: #202037 !important;
}

:global(html.dark-mode) :deep(.ant-table-tbody > tr > td) {
  color: #d6d7df !important;
  border-bottom-color: #2d2f43 !important;
  background: #1b1b31 !important;
}

:global(html.dark-mode) :deep(.ant-table-tbody > tr:hover > td) {
  background: #22223b !important;
}

:global(html.dark-mode) :deep(.ant-table-tbody .text-subtext) {
  color: #b8bac6 !important;
}

:global(html.dark-mode) :deep(.ant-table-placeholder > td) {
  background: #1b1b31 !important;
}

:global(html.dark-mode) :deep(.ant-empty-description) {
  color: #9092a1 !important;
}

/* 编辑弹窗内表单控件 */
:global(html.dark-mode) :deep(.full-modal .ant-form-item-label > label) {
  color: #c4c6d1 !important;
}

:global(html.dark-mode) :deep(.full-modal .ant-input),
:global(html.dark-mode) :deep(.full-modal .ant-input-affix-wrapper),
:global(html.dark-mode) :deep(.full-modal textarea.ant-input) {
  color: #e8e9ef !important;
  border-color: #34364c !important;
  background: #202037 !important;
}

:global(html.dark-mode) :deep(.full-modal .ant-input::placeholder),
:global(html.dark-mode) :deep(.full-modal textarea.ant-input::placeholder) {
  color: #77798c !important;
}

:global(html.dark-mode) .form-item-div {
  border-color: #34364c !important;
  background: #202037 !important;
}

:global(html.dark-mode) :deep(.full-modal .ant-alert-info) {
  color: #a9cfee !important;
  border-color: rgba(56, 139, 207, 0.28) !important;
  background: rgba(56, 139, 207, 0.09) !important;
}

:global(html.dark-mode) :deep(.full-modal .ant-alert-error) {
  color: #f0a5a8 !important;
  border-color: rgba(255, 77, 79, 0.25) !important;
  background: rgba(255, 77, 79, 0.08) !important;
}

/* 抽屉卡片 */
:global(html.dark-mode) .drawer-card-container.grid-container {
  background: transparent !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid) {
  border-color: #34364c !important;
  background: linear-gradient(180deg, #202037 0%, #1b1b31 100%) !important;
  box-shadow: none !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid:hover) {
  border-color: #50536d !important;
  background: #22223b !important;
  box-shadow: none !important;
}

:global(html.dark-mode) :deep(.drawer-label) {
  color: #9ea1af !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid .horizontal-item span) {
  color: #dcdee6 !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid .save-path-input) {
  color: #e8e9ef !important;
  border-color: #34364c !important;
  background: #202037 !important;
}

:global(html.dark-mode) :deep(.drawer-card-grid .save-path-input::placeholder) {
  color: #77798c !important;
}
/* 合集、短剧卡片按抽屉可用宽度自动排列。 */
.drawer-scroll-container .drawer-card-container.grid-container {
  display: block;

  :deep(.ant-card-body) {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(min(100%, 210px), 1fr));
    gap: 12px;
    padding: 0;
  }

  :deep(.ant-card-body)::before,
  :deep(.ant-card-body)::after {
    display: none;
  }

  :deep(.ant-card-body > .drawer-card-grid) {
    float: none;
    width: 100% !important;
    min-width: 0;
    margin: 0 !important;
  }
}
</style>

<style lang="less">
/* The account form now lives in the page, outside the legacy .full-modal. */
html.dark-mode .account-tabs-page {
  .account-config-panel {
    color: #e8e9ef;
    border-color: #34364c;
    background: #1b1b31;
  }

  .account-panel-heading,
  .account-form-actions {
    border-color: #34364c;
  }

  .account-status { color: #a5a8bb; }

  .account-config-form {
    .ant-form-item-label > label { color: #e8e9ef; }

    .form-item-div {
      border-color: #34364c !important;
      background: #202037 !important;
    }

    .ant-input,
    .ant-input-affix-wrapper {
      color: #e8e9ef;
      border-color: #45475f;
      background: #202037;
    }

    .ant-input::placeholder { color: #a0a3b7; }

    .ant-input[disabled],
    .ant-input-disabled {
      color: #a5a8bb;
      border-color: #34364c;
      background: #18182c;
    }

    .ant-switch:not(.ant-switch-checked) { background: #51536b; }
    .ant-switch-handle::before { background: #fff; }

    .ant-alert-info {
      border-color: #345170;
      background: #1b2b42;

      .ant-alert-message,
      .ant-alert-description,
      .ant-alert-icon { color: #a9cfee; }
    }

    .ant-alert-error {
      border-color: #693844;
      background: #352330;

      .ant-alert-message,
      .ant-alert-description,
      .ant-alert-icon { color: #f0a5a8; }
    }
  }
}

.full-modal {
  .ant-modal {
    max-width: 100%;
    top: 0;
    padding-bottom: 0;
    margin: 0;
  }
  .ant-modal-content {
    display: flex;
    flex-direction: column;
    height: calc(100vh);
  }
  .ant-modal-body {
    flex: 1;
  }
}

.ant-alert {
  box-sizing: border-box;
  margin: 0;
  color: rgba(0, 0, 0, 0.88);
  font-size: 14px;
  line-height: 1.5714285714;
  list-style: none;
  position: relative;
  display: flex;
  align-items: center;
  border-radius: 8px;
}
.ant-alert-small {
  padding: 8px 16px;
  font-size: 12px;
  border-radius: 4px;
}
.ant-alert-info {
  background-color: #e6f4ff;
  border: 1px solid #91caff;
}
.ant-alert-info .ant-alert-message {
  color: #1677ff;
}
.ant-alert-success {
  background-color: #daf1d3;
  border: 1px solid #5bbc51;
}
.ant-alert-success .ant-alert-message {
  color: #228b22;
}

.ant-alert-error {
  background-color: #fff1f0;
  border: 1px solid #ff4d4f;
}
.ant-alert-error .ant-alert-message {
  color: #f5222d;
}

.ant-alert-warning {
  background-color: #fffbe6;
  border: 1px solid #ffe58f;
}
.ant-alert-warning .ant-alert-message {
  color: #faad14;
}
.ant-alert-info .ant-alert-icon {
  color: #1677ff;
}
.ant-alert-warning .ant-alert-icon {
  color: #faad14;
}

.drawer-scroll-container {
  width: 100%;
  height: calc(100vh - 130px) !important;
  min-height: 300px !important;
  overflow-y: auto !important;
  overflow-x: hidden !important;
  padding: 0 8px;
  box-sizing: border-box;
  position: relative;
  z-index: 1;

  &::-webkit-scrollbar {
    width: 6px;
  }
  &::-webkit-scrollbar-track {
    background: transparent;
  }
  &::-webkit-scrollbar-thumb {
    background: rgba(0, 0, 0, 0.15);
    border-radius: 3px;
  }
  html.dark-mode &::-webkit-scrollbar-thumb {
    background: rgba(255, 255, 255, 0.2);
  }
}

.drawer-loading {
  display: flex;
  justify-content: center;
  align-items: center;
  height: 200px;
  width: 100%;
}

.loading-more {
  display: flex;
  justify-content: center;
  align-items: center;
  padding: 16px 0;
  font-size: 12px;
  color: rgba(0, 0, 0, 0.6);

  html.dark-mode & {
    color: rgba(255, 255, 255, 0.6);
  }
}

.no-more-data {
  text-align: center;
  padding: 16px 0;
  font-size: 12px;
  color: rgba(0, 0, 0, 0.45);

  html.dark-mode & {
    color: rgba(255, 255, 255, 0.45);
  }
}

/* ===== Cookie 页面全局弹窗与抽屉美化 ===== */
.full-modal .ant-modal-header {
  margin: 0;
  padding: 14px 20px;
  border-bottom: 1px solid #e8edf3;
  background: #ffffff;
}

.full-modal .ant-modal-title {
  color: #27333e;
  font-size: 16px;
  font-weight: 700;
}

.full-modal .ant-modal-body {
  padding: 16px 22px 10px;
  overflow-y: auto;
  background: #f7f9fb;
}

.full-modal .ant-modal-footer {
  padding: 10px 20px 14px;
  border-top: 1px solid #e8edf3;
  background: #ffffff;
}

.full-modal .ant-modal-footer .ant-btn {
  height: 34px;
  padding: 0 16px;
  border-radius: 8px;
}

.full-modal .ant-modal-footer .ant-btn-primary {
  border-color: #7c3aed;
  background: #7c3aed;
}

.common-drawer .ant-drawer-header {
  padding: 14px 18px;
  border-bottom: 1px solid #e8edf3;
}

.common-drawer .ant-drawer-title {
  color: #27333e;
  font-size: 15px;
  font-weight: 700;
}

.common-drawer .ant-drawer-body {
  padding: 12px;
  background: #f7f9fb;
}

html.dark-mode .full-modal .ant-modal-header,
html.dark-mode .full-modal .ant-modal-footer,
html.dark-mode .common-drawer .ant-drawer-header {
  border-color: #303247;
  background: #1b1b31;
}

html.dark-mode .full-modal .ant-modal-title,
html.dark-mode .common-drawer .ant-drawer-title {
  color: #eff0f4;
}

html.dark-mode .full-modal .ant-modal-body,
html.dark-mode .common-drawer .ant-drawer-body {
  background: #17172b;
}

/* ===== Cookie 授权页面：全局暗色主题强制覆盖 ===== */

/*
 * Ant Design Table 的真实 DOM 位于组件内部。
 * 这里放在非 scoped 的全局 style 中，直接命中 html.dark-mode，
 * 避免 scoped、:deep、:global 编译差异导致暗色样式失效。
 */
html.dark-mode .ant-table-wrapper {
  border-color: #303247 !important;
  background: #17172b !important;
  box-shadow: none !important;
}

html.dark-mode .ant-table-wrapper .ant-table-title {
  border-bottom-color: #303247 !important;
  background: #17172b !important;
}

html.dark-mode .ant-table-wrapper .ant-table,
html.dark-mode .ant-table-wrapper .ant-table-container,
html.dark-mode .ant-table-wrapper .ant-table-content,
html.dark-mode .ant-table-wrapper .ant-table-content table {
  color: #d8d9e2 !important;
  border-color: #303247 !important;
  background: #1b1b31 !important;
}

html.dark-mode .ant-table-wrapper .ant-table-thead > tr > th,
html.dark-mode .ant-table-wrapper .ant-table-thead > tr > td {
  color: #c5c7d2 !important;
  border-color: #303247 !important;
  background: #202037 !important;
}

html.dark-mode .ant-table-wrapper .ant-table-tbody > tr > td {
  color: #d6d7df !important;
  border-color: #2d2f43 !important;
  background: #1b1b31 !important;
}

html.dark-mode .ant-table-wrapper .ant-table-tbody > tr:hover > td,
html.dark-mode .ant-table-wrapper .ant-table-tbody > tr.ant-table-row:hover > td {
  background: #22223b !important;
}

html.dark-mode .ant-table-wrapper .ant-table-placeholder > td,
html.dark-mode .ant-table-wrapper .ant-table-cell-fix-left,
html.dark-mode .ant-table-wrapper .ant-table-cell-fix-right {
  background: #1b1b31 !important;
}

html.dark-mode .ant-table-wrapper .text-subtext {
  color: #b8bac6 !important;
}

html.dark-mode .ant-table-wrapper .ant-empty-description {
  color: #9092a1 !important;
}

/* 表格中的状态与操作 */
html.dark-mode .ant-table-wrapper .ant-btn-link:not(.ant-btn-dangerous) {
  color: #a970ff !important;
}

html.dark-mode .ant-table-wrapper .ant-btn-link:not(.ant-btn-dangerous):hover {
  color: #c7a6ff !important;
  background: rgba(169, 112, 255, 0.12) !important;
}

html.dark-mode .ant-table-wrapper .ant-btn-dangerous {
  color: #ff8585 !important;
}

html.dark-mode .ant-table-wrapper .ant-btn-dangerous:hover {
  color: #ffaaaa !important;
  background: rgba(255, 120, 117, 0.12) !important;
}

/* 全屏新增/编辑弹窗 */
html.dark-mode .full-modal .ant-modal-content,
html.dark-mode .full-modal .ant-modal-header,
html.dark-mode .full-modal .ant-modal-footer {
  color: #e8e9ef !important;
  border-color: #303247 !important;
  background: #1b1b31 !important;
}

html.dark-mode .full-modal .ant-modal-body {
  color: #d8d9e2 !important;
  background: #17172b !important;
}

html.dark-mode .full-modal .ant-modal-title,
html.dark-mode .full-modal .ant-form-item-label > label {
  color: #e8e9ef !important;
}

html.dark-mode .full-modal .ant-input,
html.dark-mode .full-modal .ant-input-affix-wrapper,
html.dark-mode .full-modal textarea.ant-input {
  color: #e8e9ef !important;
  border-color: #34364c !important;
  background: #202037 !important;
}

html.dark-mode .full-modal .ant-input::placeholder,
html.dark-mode .full-modal textarea.ant-input::placeholder {
  color: #77798c !important;
}

html.dark-mode .full-modal .ant-input[disabled],
html.dark-mode .full-modal .ant-input-disabled {
  color: #9ea0ad !important;
  border-color: #303247 !important;
  background: #18182c !important;
}

html.dark-mode .full-modal .form-item-div {
  border-color: #34364c !important;
  background: #202037 !important;
}

html.dark-mode .full-modal .ant-alert-info {
  color: #a9cfee !important;
  border-color: rgba(56, 139, 207, 0.28) !important;
  background: rgba(56, 139, 207, 0.09) !important;
}

html.dark-mode .full-modal .ant-alert-error {
  color: #f0a5a8 !important;
  border-color: rgba(255, 77, 79, 0.25) !important;
  background: rgba(255, 77, 79, 0.08) !important;
}

/* 收藏夹/合集/短剧抽屉 */
html.dark-mode .common-drawer .ant-drawer-content,
html.dark-mode .common-drawer .ant-drawer-wrapper-body,
html.dark-mode .common-drawer .ant-drawer-header {
  color: #e8e9ef !important;
  border-color: #303247 !important;
  background: #1b1b31 !important;
}

html.dark-mode .common-drawer .ant-drawer-body {
  color: #d8d9e2 !important;
  background: #17172b !important;
}

html.dark-mode .common-drawer .ant-drawer-title {
  color: #eff0f4 !important;
}

html.dark-mode .common-drawer .drawer-card-container.grid-container {
  background: transparent !important;
}

html.dark-mode .common-drawer .drawer-card-grid {
  color: #dcdee6 !important;
  border-color: #34364c !important;
  background: linear-gradient(180deg, #202037 0%, #1b1b31 100%) !important;
  box-shadow: none !important;
}

html.dark-mode .common-drawer .drawer-card-grid:hover {
  border-color: #50536d !important;
  background: #22223b !important;
  box-shadow: none !important;
}

html.dark-mode .common-drawer .drawer-label {
  color: #9ea1af !important;
}

html.dark-mode .common-drawer .drawer-card-grid .horizontal-item span {
  color: #dcdee6 !important;
}

html.dark-mode .common-drawer .save-path-input {
  color: #e8e9ef !important;
  border-color: #34364c !important;
  background: #202037 !important;
}

html.dark-mode .common-drawer .save-path-input::placeholder {
  color: #77798c !important;
}

.cookie-editor-fullscreen {
  overflow: hidden;

  .ant-modal {
    top: 0;
    width: 100% !important;
    max-width: 100%;
    margin: 0;
    padding: 0;
  }
  .ant-modal-content {
    display: flex;
    flex-direction: column;
    height: 100vh;
    height: 100dvh;
    border-radius: 0 !important;
    overflow: hidden;
  }
  .ant-modal-header, .ant-modal-footer { flex: 0 0 auto; }
  .ant-modal-header { padding: 18px 24px; }
  .ant-modal-footer { padding: 14px 24px; }
  .ant-modal-body {
    display: flex;
    flex: 1 1 0;
    min-height: 0;
    padding: 20px 24px !important;
    overflow: hidden;
  }
  .ant-input-textarea { display: flex; flex: 1; min-height: 0; }
  textarea.cookie-expanded-editor {
    flex: 1;
    height: 100% !important;
    max-height: none;
    min-height: 0;
    padding: 16px 18px;
    border-radius: 10px;
    font-size: 14px;
    line-height: 1.8;
    resize: none;
    overflow: auto;
    scrollbar-width: thin;
    scrollbar-color: rgba(124, 58, 237, 0.4) transparent;
    scrollbar-gutter: stable;
    &::-webkit-scrollbar { width: 8px; height: 8px; }
    &::-webkit-scrollbar-track { background: transparent; }
    &::-webkit-scrollbar-thumb { border: 2px solid transparent; border-radius: 8px; background: rgba(124, 58, 237, 0.4); background-clip: padding-box; }
    &::-webkit-scrollbar-thumb:hover { background-color: #7c3aed; }
    &::-webkit-scrollbar-button { display: none; width: 0; height: 0; }
    &::-webkit-scrollbar-corner { background: transparent; }
    &:focus { border-color: #7c3aed; box-shadow: 0 0 0 2px rgba(124, 58, 237, 0.1); }
  }
  .ant-modal-footer .ant-btn-primary { background: #7c3aed; border-color: #7c3aed; }
}
@media (max-width: 600px) {
  .cookie-editor-fullscreen .ant-modal-body { padding: 12px !important; }
  .cookie-editor-fullscreen .ant-modal-header, .cookie-editor-fullscreen .ant-modal-footer { padding: 14px 16px; }
}
</style>
