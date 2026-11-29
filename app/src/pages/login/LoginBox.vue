<template>
  <ThemeProvider :color="{
      middle: { 'bg-base': 'transparent' },
      primary: { DEFAULT: '#1677ff', hover: '#4096ff' }
    }">
    <section class="login-card">
      <div class="brand-block">
        <img src="/logo.png" alt="抖小云 Logo" class="brand-logo" />
        <h1 class="brand-title">抖小云</h1>
        <p class="brand-subtitle">轻松同步你喜欢的抖音视频</p>
      </div>

      <a-form :model="form" :wrapperCol="{ span: 24 }" @finish="login" class="login-form">
        <a-form-item :required="true" name="username" :validate-status="usernameStatus" class="form-item">
          <a-input v-model:value="form.username" autocomplete="new-username" placeholder="用户名" class="login-input">
            <template #prefix>
              <svg class="input-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
                <path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"></path>
                <circle cx="12" cy="7" r="4"></circle>
              </svg>
            </template>
          </a-input>
        </a-form-item>

        <a-form-item :required="true" name="password" :validate-status="passwordStatus" class="form-item">
          <a-input v-model:value="form.password" autocomplete="new-password" placeholder="密码" class="login-input" :type="showPassword ? 'text' : 'password'">
            <template #prefix>
              <svg class="input-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
                <rect x="3" y="11" width="18" height="10" rx="2"></rect>
                <path d="M7 11V7a5 5 0 0 1 10 0v4"></path>
              </svg>
            </template>
            <template #suffix>
              <button class="password-toggle" type="button" @click="showPassword = !showPassword">
                <EyeOutlined v-if="showPassword" aria-label="隐藏密码" />
                <EyeInvisibleOutlined v-else aria-label="显示密码" />
              </button>
            </template>
          </a-input>
        </a-form-item>

        <div class="form-options">
          <a-checkbox v-model:checked="rememberPassword" class="remember-check">记住密码</a-checkbox>
          <button class="forgot-link" type="button" @click="handleForgotPassword">忘记密码?</button>
        </div>

        <!-- 登录按钮 -->
        <a-button html-type="submit" class="login-submit h-[48px] md:h-[52px] w-full rounded-lg transition-all duration-300 hover:bg-primary/90 bg-primary border-primary text-white text-base font-medium shadow-md" type="primary" :loading="loading" :disabled="loading" aria-label="登录">
          <span v-if="!loading">登录</span>
          <span v-else>登录中...</span>
        </a-button>
        <div class="login-submit-status" aria-live="polite">{{ loading ? '正在登录，请稍候' : '' }}</div>
      </a-form>
    </section>
  </ThemeProvider>

  <a-modal v-model:visible="forgotModalVisible" width="min(500px, 92vw)" centered :mask-closable="false" :footer="null" wrapClassName="forgot-modal-wrap">
    <template #title>
      <div class="reset-modal-title">
        <span class="reset-modal-icon" aria-hidden="true">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
            <rect x="3" y="10" width="18" height="11" rx="2"></rect>
            <path d="M7 10V7a5 5 0 0 1 9.6-2"></path>
            <path d="M16 2v5h5"></path>
          </svg>
        </span>
        <span class="reset-modal-heading">
          <strong>找回登录密码</strong>
          <small>按下面步骤在 NAS 上重置</small>
        </span>
      </div>
    </template>

    <div class="reset-guide">
      <div class="reset-tip">
        这是本地部署工具，密码需要在应用数据目录中重置。
      </div>

      <div class="reset-step">
        <span class="step-number">1</span>
        <div>在 <code>db</code> 目录下新建文本文件，命名为 <code>pwd.txt</code></div>
      </div>
      <div class="reset-step">
        <span class="step-number">2</span>
        <div>写入新的密码；留空则重置为默认密码 <code>douyin2026</code></div>
      </div>
      <div class="reset-step">
        <span class="step-number">3</span>
        <div>重启 Docker 服务或飞牛上的抖小云应用，再使用新密码登录</div>
      </div>

      <div class="reset-actions">
        <a-button type="primary" class="reset-close-button" @click="forgotModalVisible = false">
          我知道了
        </a-button>
      </div>
    </div>
  </a-modal>
</template>

<script lang="ts" setup>
import { reactive, ref, onMounted, computed } from 'vue';
import { useAccountStore } from '@/store';
import { ThemeProvider } from 'stepin';
import { EyeOutlined, EyeInvisibleOutlined } from '@ant-design/icons-vue';
import { message } from 'ant-design-vue';

// 控制密码显示/隐藏的状态
const showPassword = ref(false);
// 记住密码状态
const rememberPassword = ref(false);
// 加载状态
const loading = ref(false);
// 忘记密码弹窗显示状态
const forgotModalVisible = ref(false);

// 表单状态（用于输入框验证反馈）
const form = reactive({
  username: '',
  password: '',
});
const usernameStatus = computed(() => (form.username ? 'success' : ''));
const passwordStatus = computed(() => (form.password ? 'success' : ''));

export interface LoginFormProps {
  username: string;
  password: string;
}

const emit = defineEmits<{
  (e: 'success', fields: LoginFormProps): void;
  (e: 'failure', reason: string, fields: LoginFormProps): void;
  (e: 'register'): void;
  (e: 'forgot-password'): void;
}>();

const accountStore = useAccountStore();

// 页面加载时读取本地存储的记住密码信息
onMounted(() => {
  const savedUser = localStorage.getItem('rememberedUser');
  if (savedUser) {
    try {
      const { username, password } = JSON.parse(savedUser);
      form.username = username;
      form.password = password;
      rememberPassword.value = true;
    } catch (e) {
      console.error('读取保存的用户信息失败', e);
      localStorage.removeItem('rememberedUser');
    }
  }
});

// 登录处理
async function login(params: LoginFormProps) {
  // 简单表单验证
  if (!params.username) {
    message.warning('请输入用户名');
    return;
  }
  if (!params.password) {
    message.warning('请输入密码');
    return;
  }

  loading.value = true;

  // 根据记住密码状态保存/清除用户信息
  if (rememberPassword.value) {
    localStorage.setItem(
      'rememberedUser',
      JSON.stringify({
        username: params.username,
        password: params.password,
      })
    );
  } else {
    localStorage.removeItem('rememberedUser');
  }

  try {
    const res = await accountStore.login(params.username, params.password);
    emit('success', params);
    console.log(res);
    message.success('登录成功！');
  } catch (e: any) {
    emit('failure', e.message || '登录失败', params);
    message.error(e?.message || e?.data?.message || '登录失败，请重试');
  } finally {
    loading.value = false;
  }
}

// 忘记密码处理 - 打开弹窗
function handleForgotPassword() {
  forgotModalVisible.value = true;
  emit('forgot-password');
}

// 注册处理
function handleRegister() {
  emit('register');
}
</script>

<style scoped>
/* 全局布局适配 - 替代原外层容器的样式 */
:root {
  -webkit-text-size-adjust: 100%; /* 禁止iOS文本缩放 */
  -webkit-font-smoothing: antialiased; /* 优化字体渲染 */
}

body {
  margin: 0;
  padding: 0;
  overflow-x: hidden;
  min-height: 100vh;
  font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
  /* 全局居中布局 */
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 4px;
}

/* 登录卡片核心样式 */
.login-box {
  box-sizing: border-box;
  touch-action: manipulation; /* 优化触摸性能 */
  position: relative;
  z-index: 1;
  /* 移动端全屏，PC端保留原max-w-md（默认28rem/448px）+ 90vw限制 */
}

/* 移动端适配（<768px） */
@media (max-width: 767.98px) {
  body {
    padding: 0;
  }
  .login-box {
    max-width: 100vw !important; /* 移动端全屏 */
    min-height: 100vh;
    min-height: 100dvh;
    border: none !important;
    border-radius: 0 !important;
    box-shadow: none !important;
    padding: 20px 16px !important;
    padding-top: clamp(48px, 14vh, 112px) !important;
    padding-bottom: max(24px, env(safe-area-inset-bottom)) !important;
  }
  .third-title {
    font-size: 1.25rem !important;
  }
  ::v-deep(.ant-input) {
    font-size: 14px; /* 移动端字体适配 */
  }
}

/* 小屏手机额外适配 */
@media (max-width: 480px) {
  .login-box {
    padding-top: 15vh !important;
  }
}

/* PC端样式（保留原有宽度，仅调小最大宽度） */
@media (min-width: 768px) {
  body {
    padding: 8px;
  }
  .login-box {
    /* 原宽度是 min(448px, 90vw)，现调整为更小的数值，比如 380px（可根据需求修改） */
    max-width: min(340px, 90vw) !important;
    min-height: auto !important;
    border: 1px solid #e5e7eb !important;
    border-radius: 1rem !important;
    box-shadow: 0 10px 15px -3px rgb(0 0 0 / 0.1) !important;
    padding-top: 0 !important;
  }
}

/* 输入框聚焦动画优化 */
::v-deep(.ant-input) {
  box-sizing: border-box;
}
::v-deep(.ant-input:focus) {
  box-shadow: 0 0 0 2px rgba(79, 70, 229, 0.2) !important;
  border-color: #4f46e5 !important;
  outline: none; /* 移除默认轮廓 */
}

/* 复选框样式优化 */
::v-deep(.ant-checkbox-checked .ant-checkbox-inner) {
  background-color: #4f46e5 !important;
  border-color: #4f46e5 !important;
}
::v-deep(.ant-checkbox:hover .ant-checkbox-inner) {
  border-color: #4f46e5 !important;
}
::v-deep(.ant-checkbox) {
  transform: scale(0.9); /* 移动端复选框适当缩小 */
}

/* 按钮样式优化 */
::v-deep(.ant-btn-primary) {
  background-color: #4f46e5 !important;
  border-color: #4f46e5 !important;
  box-sizing: border-box;
}
.login-submit {
  min-height: 48px;
  touch-action: manipulation;
  -webkit-tap-highlight-color: transparent;
  transform: translateZ(0);
}
.login-submit:active {
  transform: scale(0.985);
}
.login-submit-status {
  min-height: 18px;
  padding-top: 4px;
  color: #64748b;
  font-size: 12px;
  text-align: center;
}

@media (hover: none) {
  .login-box,
  .login-box:hover {
    transform: none !important;
  }
}
::v-deep(.ant-btn-primary:hover) {
  background-color: #4338ca !important;
  border-color: #4338ca !important;
}
::v-deep(.ant-btn-primary:focus) {
  box-shadow: 0 0 0 2px rgba(79, 70, 229, 0.3) !important;
  outline: none;
}

/* 加载状态动画优化 */
::v-deep(.ant-btn-loading .ant-btn-loading-icon) {
  margin-right: 8px !important;
}

/* 弹窗样式美化 */
::v-deep(.forgot-modal .ant-modal-header) {
  border-radius: 12px 12px 0 0;
  background: #f9fafb;
  border-bottom: 1px solid #e5e7eb;
}
::v-deep(.forgot-modal .ant-modal-title) {
  color: #1f2937;
  font-weight: 600;
  font-size: 16px;
}
::v-deep(.forgot-modal .ant-modal-body) {
  padding: 16px 20px;
}
::v-deep(.forgot-modal .ant-modal-content) {
  border-radius: 12px;
  box-shadow: 0 20px 25px -5px rgb(0 0 0 / 0.1), 0 8px 10px -6px rgb(0 0 0 / 0.1);
  overflow: hidden;
}

/* 防止点击闪烁和触摸高亮 */
* {
  -webkit-tap-highlight-color: transparent;
  tap-highlight-color: transparent;
}

/* 平滑滚动 */
html {
  scroll-behavior: smooth;
  overflow-x: hidden; /* 防止移动端横向滚动 */
}
</style>
