import { createRouter, createWebHistory } from 'vue-router';
import type { Permission } from './api/contracts';

declare module 'vue-router' {
  interface RouteMeta {
    needs?: Permission;
  }
}

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'look', component: () => import('./views/LookView.vue') },
    { path: '/history', name: 'history', component: () => import('./views/HistoryView.vue') },
    { path: '/search', name: 'search', component: () => import('./views/SearchView.vue') },
    { path: '/entries', name: 'entries', component: () => import('./views/EntriesView.vue') },
    { path: '/sources', name: 'sources', component: () => import('./views/SourcesView.vue') },
    { path: '/deliveries/:id(\\d+)', name: 'delivery', component: () => import('./views/DeliveryView.vue'), props: (to) => ({ id: Number(to.params.id) }), meta: { needs: 'publish' } },
    { path: '/:path(.*)*', name: 'not-found', component: () => import('./views/NotFoundView.vue') },
  ],
});
