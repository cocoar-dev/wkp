<script setup lang="ts">
import { CoarAvatar, CoarButton, CoarNavbar, CoarOverlayHost, CoarPopover, CoarSpinner, useOverlay } from '@cocoar/vue-ui';
import { computed, watch, watchEffect } from 'vue';
import { useRoute } from 'vue-router';
import BrandMark from './components/BrandMark.vue';
import PageLinks from './components/PageLinks.vue';
import SettingsPanel from './components/SettingsPanel.vue';
import StateMessage from './components/StateMessage.vue';
import { initials } from './domain/names';
import { useFeedback } from './feedback';
import { useText } from './i18n';
import { narrow } from './preferences';
import { loadSession, may, session, signIn } from './session';
import SignInView from './views/SignInView.vue';
import { refreshWaiting } from './waiting';

const route = useRoute();
const { t } = useText();
const { describe } = useFeedback();
const overlays = useOverlay();
const allowed = computed(() => may(route.meta.needs ?? 'read'));

const titles = { look: 'nav.look', search: 'nav.search', entries: 'nav.entries', sources: 'nav.sources', delivery: 'nav.sources' } as const;
watchEffect(() => {
  if (session.state === 'signed_out') return void (document.title = `${t('signIn.action')} · ${t('app.name')}`);
  const page = titles[route.name as keyof typeof titles];
  document.title = page ? `${t(page)} · ${t('app.name')}` : t('app.name');
});
watch(() => session.state, (state) => {
  if (state === 'ready') void refreshWaiting();
  // An open dialog would lie over the sign-in page and keep the keyboard to itself.
  if (state === 'signed_out') overlays.closeAll();
});
</script>

<template>
  <a class="visually-hidden" href="#content">{{ t('app.skip') }}</a>
  <div v-if="session.state === 'loading'" class="middle"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
  <SignInView v-else-if="session.state === 'signed_out' && session.ownPage" />
  <main v-else-if="session.state !== 'ready'" class="middle">
    <StateMessage v-if="session.state === 'signed_out'" icon="lock" :title="t('signIn.title')" :text="t('signIn.needed')">
      <CoarButton icon-start="log-in" @click="signIn">{{ t('signIn.action') }}</CoarButton>
    </StateMessage>
    <StateMessage v-else icon="triangle-alert" :title="t('error.title')" :text="describe(session.error)">
      <CoarButton icon-start="refresh-cw" @click="loadSession">{{ t('action.reload') }}</CoarButton>
    </StateMessage>
  </main>
  <!-- Stays as it is while somebody whose session ended signs in again. -->
  <div v-if="session.me" v-show="session.state === 'ready'" class="shell">
    <CoarNavbar class="top" :elevated="false" bordered>
      <template #start>
        <RouterLink class="plain brand" :to="{ name: 'look' }"><BrandMark /><span>{{ t('app.name') }}</span></RouterLink>
        <PageLinks v-if="!narrow" class="links" />
      </template>
      <template #end>
        <CoarPopover mode="click">
          <CoarAvatar shape="square" :name="session.me?.name" :initials="initials(session.me?.name ?? '')" size="s" clickable :aria-label="t('settings.title')" />
          <template #content><SettingsPanel /></template>
        </CoarPopover>
      </template>
    </CoarNavbar>
    <main id="content" tabindex="-1">
      <RouterView v-if="allowed" />
      <div v-else class="middle">
        <StateMessage icon="lock" :title="t('forbidden.title')" :text="t(may('read') ? 'forbidden.text' : 'forbidden.noRead')" />
      </div>
    </main>
    <PageLinks v-if="narrow" below />
  </div>
  <CoarOverlayHost />
</template>

<style scoped>
.shell { display: grid; grid-template: auto minmax(0, 1fr) auto / minmax(0, 1fr); height: 100dvh; }
.brand { display: inline-flex; align-items: center; gap: var(--coar-spacing-s); font: 620 19px/1 var(--coar-font-family-title); letter-spacing: -0.01em; white-space: nowrap; }
.links { margin-left: var(--coar-spacing-l); }
main { min-height: 0; outline: none; }
.middle { display: grid; place-items: center; height: 100%; }
</style>
