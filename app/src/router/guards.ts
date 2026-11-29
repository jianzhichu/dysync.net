import { NavigationGuard, NavigationHookAfter } from 'vue-router';
import http from '@/store/http';
import { useAccountStore, useMenuStore } from '@/store';
import { useAuthStore } from '@/plugins';
import NProgress from 'nprogress';
import 'nprogress/nprogress.css';

NProgress.configure({ showSpinner: false });

interface NaviGuard {
  before?: NavigationGuard;
  after?: NavigationHookAfter;
}

const loginGuard: NavigationGuard = function (to, from, next) {
  const authorized = http.checkAuthorization();
  if (authorized && (to.path === '/' || to.path === '/login')) {
    const mobile = window.innerWidth < 768 || /iphone|android|ipad|mobile/i.test(navigator.userAgent);
    next(mobile ? '/mobile' : '/dashboard');
    return;
  }
  if (!authorized && !/^\/(init|login|home)?$/.test(to.path)) {
    console.log(to.fullPath)
    const account = useAccountStore();
    account.setLogged(false);
    next('/login');
  } else {
    next();
  }
};
// 进度条
const ProgressGuard: NaviGuard = {
  before(to, from, next) {
    NProgress.start();
    next();
  },
  after(to, from) {
    NProgress.done();
  },
};

const AuthGuard: NaviGuard = {
  before(to, from, next) {
    const { hasAuthority } = useAuthStore();
    if (to.meta?.permission && !hasAuthority(to.meta?.permission)) {
      next({ name: '403', query: { permission: to.meta.permission, path: to.fullPath } });
    } else {
      next();
    }
  },
};

const ForbiddenGuard: NaviGuard = {
  before(to, from, next) {
    if (to.name === '403' && (to.query.permission || to.query.path)) {
      to.fullPath = to.fullPath
        .replace(/permission=[^&=]*&?/, '')
        .replace(/&?path=[^&=]*&?/, '')
        .replace(/\?$/, '');
      to.params.permission = to.query.permission;
      to.params.path = to.query.path;
      delete to.query.permission;
      delete to.query.path;
    }
    next();
  },
};

// 404 not found
const NotFoundGuard: NaviGuard = {
  before(to, from, next) {
    const { loading } = useMenuStore();
    if (to.meta._is404Page && loading) {
      to.params.loading = true as any;
    }
    next();
  },
};

export default {
  before: [ProgressGuard.before, loginGuard, AuthGuard.before, ForbiddenGuard.before, NotFoundGuard.before],
  after: [ProgressGuard.after],
};
