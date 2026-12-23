<script setup lang="ts">
import { CoarButton, CoarFormField, CoarSegmentedControl } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { auth } from '../api/client';
import { useFeedback } from '../feedback';
import { type Language, useText } from '../i18n';
import { NoPasskey, canUsePasskeys, setUpPasskey } from '../passkey';
import { theme } from '../preferences';
import { session } from '../session';

const { t, language, setLanguage } = useText();
const { done, fail } = useFeedback();
const settingUp = ref(false);
const languages: { value: Language; label: string }[] = [
  { value: 'de', label: 'Deutsch' },
  { value: 'en', label: 'English' },
];
const themes = computed(() => [
  { value: 'light' as const, label: t('settings.light') },
  { value: 'dark' as const, label: t('settings.dark') },
  { value: 'system' as const, label: t('settings.system') },
]);

async function addPasskey(): Promise<void> {
  settingUp.value = true;
  try {
    await setUpPasskey();
    done(t('settings.passkeyDone.title'), t('settings.passkeyDone.text'));
  } catch (error) {
    // Whoever cancels knows.
    if (!(error instanceof NoPasskey)) fail(error);
  } finally {
    settingUp.value = false;
  }
}

async function signOut(): Promise<void> {
  try {
    await auth.signOut();
    location.assign('/');
  } catch (error) {
    fail(error);
  }
}
</script>

<template>
  <div class="settings">
    <div>
      <strong>{{ session.me?.name }}</strong>
      <p v-if="session.me?.signIn === 'development'" class="muted small">{{ t('settings.development') }}</p>
    </div>
    <CoarFormField :label="t('settings.language')">
      <CoarSegmentedControl :model-value="language" :options="languages" :aria-label="t('settings.language')" full-width @update:model-value="setLanguage" />
    </CoarFormField>
    <CoarFormField :label="t('settings.theme')">
      <CoarSegmentedControl v-model="theme" :options="themes" :aria-label="t('settings.theme')" full-width />
    </CoarFormField>
    <CoarButton v-if="canUsePasskeys && session.me?.passkeys" variant="secondary" size="s" icon-start="fingerprint-pattern" :loading="settingUp" @click="addPasskey">{{ t('settings.passkey') }}</CoarButton>
    <CoarButton v-if="session.me?.signIn === 'oidc'" variant="secondary" size="s" icon-start="log-out" @click="signOut">{{ t('settings.signOut') }}</CoarButton>
  </div>
</template>

<style scoped>
.settings {
  display: grid;
  gap: 16px;
  width: 260px;
  padding: 16px;
}
</style>
