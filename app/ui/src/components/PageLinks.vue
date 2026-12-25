<script setup lang="ts">
import { CoarBadge, CoarIcon } from '@cocoar/vue-ui';
import { computed } from 'vue';
import { useRoute } from 'vue-router';
import { useText } from '../i18n';
import { waiting } from '../waiting';

/** The pages in the bar at the top, or within reach of the thumb on phones. */
defineProps<{ below?: boolean }>();
const { t } = useText();
const route = useRoute();
const pages = computed(() => [
  { name: 'look', icon: 'map-pin', count: 0 },
  { name: 'history', icon: 'history', count: 0 },
  { name: 'search', icon: 'search', count: 0 },
  { name: 'entries', icon: 'pencil', count: waiting.reviews },
  { name: 'sources', icon: 'database', count: waiting.deliveries },
] as const);
const current = computed(() => (route.name === 'delivery' ? 'sources' : route.name));
</script>

<template>
  <nav :class="{ below }" :aria-label="t('app.navigation')">
    <RouterLink v-for="page in pages" :key="page.name" class="plain" :to="{ name: page.name }" :aria-current="current === page.name ? 'page' : undefined">
      <CoarIcon v-if="below" :name="page.icon" size="m" />
      <span>{{ t(`nav.${page.name}`) }}</span>
      <CoarBadge v-if="page.count" :content="page.count" :max="99" size="s" variant="primary" />
    </RouterLink>
  </nav>
</template>

<style scoped>
nav { display: flex; gap: var(--coar-spacing-xs); }
a { position: relative; display: inline-flex; align-items: center; gap: 6px; height: 36px; padding: 0 12px; border-radius: var(--coar-button-radius); color: var(--coar-text-neutral-secondary); font-size: 15px; font-weight: 500; transition: background var(--coar-duration-fast) var(--coar-ease-out); }
a:hover { background: var(--coar-background-neutral-tertiary); }
a[aria-current] { background: var(--coar-background-neutral-tertiary); color: var(--coar-text-neutral-primary); font-weight: 600; }
.below { padding: 4px 4px calc(4px + env(safe-area-inset-bottom)); border-top: 1px solid var(--coar-border-neutral-tertiary); background: var(--coar-background-neutral-primary); }
.below a { flex: 1; flex-direction: column; justify-content: center; gap: 2px; height: 50px; padding: 0 2px; font-size: 12px; }
.below a[aria-current] { background: none; color: var(--coar-text-accent-primary); font-weight: 650; }
.below a > :nth-child(3) { position: absolute; top: 0; left: calc(50% + 8px); }
</style>
