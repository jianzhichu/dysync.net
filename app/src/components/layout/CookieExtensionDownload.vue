<script setup lang="ts">
import { ref } from 'vue';
import { StepinHeaderAction } from 'stepin';
import { ApiOutlined, DownloadOutlined } from '@ant-design/icons-vue';

const visible = ref(false);
</script>

<template>
  <StepinHeaderAction>
    <a-tooltip title="Cookie 获取插件" placement="bottom">
      <button class="cookie-extension-action" type="button" aria-label="下载 Cookie 获取插件" @click="visible = true">
        <ApiOutlined />
      </button>
    </a-tooltip>
  </StepinHeaderAction>
  <a-modal v-model:visible="visible" title="Cookie 获取插件" :footer="null" :width="540">
    <div class="cookie-extension-guide">
      <p>在已登录抖音的 Chrome / Edge 中获取 Cookie，并更新到 dysync 账号。</p>
      <a-button type="primary" href="/douyin-cookie.zip" download="douyin-cookie.zip">
        <template #icon><DownloadOutlined /></template>
        下载插件
      </a-button>
      <h3>安装方法</h3>
      <ol>
        <li>下载并解压压缩包，保留解压后的文件夹。</li>
        <li>Chrome 打开 <code>chrome://extensions</code>；Edge 打开 <code>edge://extensions</code>。</li>
        <li>开启「开发者模式」，点击「加载已解压的扩展程序」（Chrome 也称「加载未打包的扩展程序」）。</li>
        <li>选择包含 <code>manifest.json</code> 的文件夹，在浏览器工具栏的扩展菜单中固定插件。</li>
      </ol>
      <h3>使用方法</h3>
      <ol>
        <li>切换到已经登录抖音的网页，打开插件并点击「获取 Cookie」，页面刷新后等待获取。</li>
        <li>可直接复制 Cookie；也可填写 dysync 地址、用户名和密码，点击「登录并连接」。首次连接请允许浏览器的访问请求。</li>
        <li>选择要更新的账号，点击「校验并更新」。</li>
      </ol>
      <p class="cookie-extension-tip">地址可省略 http://，只填写 IP 时默认使用 10101 端口。无需安装其他组件。</p>
      <p class="cookie-extension-tip">更新插件时替换原文件夹中的文件，再到扩展管理页点击刷新。Cookie 是账号凭证，请勿分享给他人。</p>
    </div>
  </a-modal>
</template>

<style scoped>
.cookie-extension-action { display: inline-flex; align-items: center; justify-content: center; padding: 4px; border: 0; background: transparent; color: inherit; cursor: pointer; font-size: 20px; }
.cookie-extension-action:hover { color: #1890ff; }
.cookie-extension-action:focus-visible { outline: 2px solid #1890ff; outline-offset: 3px; border-radius: 4px; }
.cookie-extension-guide h3 { margin: 20px 0 8px; }
.cookie-extension-guide ol { padding-left: 22px; }
.cookie-extension-guide li { margin-bottom: 8px; line-height: 1.7; }
.cookie-extension-guide code { overflow-wrap: anywhere; }
.cookie-extension-tip { color: #888; font-size: 13px; line-height: 1.7; }
</style>
