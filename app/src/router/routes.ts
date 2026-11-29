import { RouteRecordRaw } from 'vue-router';

const routes: RouteRecordRaw[] = [

  {
    path: '/',
    name: 'login',
    redirect: '/login',
    meta: {
      title: '登录',
      renderMenu: false,
      icon: 'CreditCardOutlined',
    },
    children: null,
    component: () => import('@/pages/login'),
  },
  {
    path: '/mobile',
    name: 'mobile-legacy',
    redirect: '/dashboard',
    meta: {
      title: '移动端兼容入口',
      renderMenu: false,
      icon: 'CreditCardOutlined',
    },
    children: null,
  },

  {
    path: '/',
    name: 'init',
    redirect: '/init',
    meta: {
      title: '初始化',
      renderMenu: false,
      icon: 'CreditCardOutlined',
    },
    children: null,
    component: () => import('@/pages/desk/index.vue'),
  },
  // {
  //   path: '/',
  //   name: 'init',
  //   redirect: '/init',
  //   meta: {
  //     title: '初始化',
  //     renderMenu: false,
  //     icon: 'CreditCardOutlined',
  //   },
  //   children: null,
  //   component: () => import('@/pages/init'),
  // },

  {
    path: '/front',
    name: '前端',
    meta: {
      renderMenu: false,
    },
    component: () => import('@/components/layout/FrontView.vue'),
    children: [
      {
        path: '/login',
        name: '登录',
        meta: {
          icon: 'LoginOutlined',
          view: 'blank',
          target: '_blank',
          cacheable: false,
        },
        component: () => import('@/pages/login'),
      },
      {
        path: '/init',
        name: 'init',
        meta: {
          icon: 'LoginOutlined',
          view: 'blank',
          target: '_blank',
          cacheable: false,
        },
        children: null,
        component: () => import('@/pages/desk/index.vue'),
      },
      {
        path: '/author-videos',
        name: 'author-videos',
        meta: {
          renderMenu: false,
          view: 'blank',
          target: '_blank',
          cacheable: false,
        },
        component: () => import('@/pages/workplace/AuthorVideos.vue'),
      },
      {
        // 手机端的「我的抖音」：全屏独立页面
        path: '/me',
        name: 'me',
        meta: {
          renderMenu: false,
          view: 'blank',
          target: '_blank',
          cacheable: false,
        },
        component: () => import('@/pages/feed/index.vue'),
      },
      // {
      //   path: '/init',
      //   name: '初始化',
      //   meta: {
      //     icon: 'LoginOutlined',
      //     view: 'blank',
      //     target: '_blank',
      //     cacheable: false,
      //   },
      //   component: () => import('@/pages/init'),
      // },
    ],
  },
  {
    path: '/403',
    name: '403',
    props: true,
    meta: {
      renderMenu: false,
    },
    component: () => import('@/pages/Exp403.vue'),
  },

  // {
  //   id: 1,
  //   name: '解析记录',
  //   title: '解析记录',
  //   icon: 'DashboardOutlined',
  //   badge: '',
  //   target: '_self',
  //   path: '/workplace',
  //   component: () => import('@/pages/workplace/Records.vue'),
  //   renderMenu: true,
  //   parent: null,
  //   permission: null,
  //   cacheable: false,
  // },
  {
    path: '/dashboard',
    name: '数据看板',
    meta: {
      icon: 'RadarChartOutlined',
      mobileTitle: '数据看板',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/workplace/statics.vue'),
  },
  {
    path: '/douyin',
    name: '我的抖音',
    meta: {
      icon: 'PlayCircleOutlined',
      view: 'self',
      target: '_self',
      renderMenu: false,
      cacheable: false,
    },
    component: () => import('@/pages/feed/index.vue'),
  },
  {
    path: '/workplace',
    name: '同步记录',
    meta: {
      icon: 'SwapOutlined',
      mobileTitle: '同步记录',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/workplace/Workplace.vue'),
  },
  {
    path: '/tasks',
    name: '任务中心',
    meta: {
      icon: 'ProfileOutlined',
      mobileTitle: '任务中心',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/tasks/index.vue'),
  },
  {
    path: '/follow',
    name: '关注列表',
    meta: {
      icon: 'HeartOutlined',
      mobileTitle: '关注博主',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/followd/index.vue'),
  },
  {
    path: '/cok',
    name: '抖音授权',
    meta: {
      icon: 'SafetyCertificateOutlined',
      mobileTitle: '抖音授权',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/cok/Table.vue'),
  },

  {
    path: '/set',
    name: '系统配置',
    meta: {
      icon: 'SettingOutlined',
      mobileTitle: '系统设置',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/set/AppSet.vue'),
  },
  {
    path: '/database-switch',
    name: '源数据库',
    meta: {
      icon: 'DatabaseOutlined',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/database/index.vue'),
  },
  // {
  //   // id: 3,
  //   name: '系统日志',
  //   // title: '系统日志',
  //   icon: 'UnorderedListOutlined',
  //   badge: '',
  //   target: '_self',
  //   path: '/logs',
  //   component: () => import('@/pages/mylogs/MyLogs.vue'),
  //   renderMenu: true,
  //   parent: null,
  //   permission: null,
  //   cacheable: false,
  // },

  {
    path: '/logs',
    name: '系统日志',
    meta: {
      icon: 'UnorderedListOutlined',
      mobileTitle: '系统日志',
      view: 'self',
      target: '_self',
      renderMenu: true,
      cacheable: false,
    },
    component: () => import('@/pages/mylogs/MyLogs.vue'),
  },
  {
    path: '/:pathMatch(.*)*',
    name: '404',
    props: true,
    meta: {
      icon: 'CreditCardOutlined',
      renderMenu: false,
      cacheable: false,
      _is404Page: true,
    },
    component: () => import('@/pages/Exp404.vue'),
  },
];

export default routes;
