<script setup lang="ts">
import { CoarButton, CoarDivider, CoarFormField, CoarNotice, CoarOtpInput, CoarTextInput } from '@cocoar/vue-ui';
import { computed, nextTick, onUnmounted, ref, shallowRef, useTemplateRef } from 'vue';
import { ApiError, auth } from '../api/client';
import BrandMark from '../components/BrandMark.vue';
import WeatherChart from '../components/WeatherChart.vue';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { NoPasskey, canUsePasskeys, passkeyHere, rememberPasskey, setUpPasskey, signInWithPasskey } from '../passkey';
import { loadSession, providerPage, recognise, session } from '../session';

/** Digits of a code, and how long Modgud waits before it sends another one. */
const DIGITS = 6;
const PAUSE = 120_000;

const { t, language, setLanguage } = useText();
const { describe } = useFeedback();

const step = ref<'start' | 'code' | 'offer'>('start');
const email = ref('');
const code = ref('');
const tried = ref(false);
const running = ref<'passkey' | 'code' | null>(null);
const failure = shallowRef<unknown>(null);
const mayResend = ref(false);
const resent = ref(false);
const heading = useTemplateRef('heading');
const page = useTemplateRef('page');

/** The likely one first: whoever used a passkey here before wants it again. */
const ways: ('email' | 'passkey')[] = !canUsePasskeys ? ['email'] : passkeyHere() === 'used' ? ['passkey', 'email'] : ['email', 'passkey'];
const part = computed(() => (step.value === 'start' && session.me ? 'expired' : step.value));
const missing = computed(() => !/^\S+@\S+$/.test(email.value.trim()));

const refusal = computed(() => (failure.value instanceof ApiError ? failure.value.code : null));
const problem = computed(() => {
  if (!failure.value) return null;
  if (failure.value instanceof NoPasskey) return t(step.value === 'offer' ? 'signIn.problem.notSetUp' : 'signIn.problem.noPasskey');
  // The API uses these codes for other things as well.
  if (refusal.value === 'unavailable' || refusal.value === 'not_kept') return t(`signIn.problem.${refusal.value}`);
  return describe(failure.value);
});

async function run(what: 'passkey' | 'code', action: () => Promise<void>): Promise<void> {
  if (running.value) return;
  [running.value, failure.value] = [what, null];
  try {
    await action();
  } catch (error) {
    failure.value = error;
  } finally {
    running.value = null;
  }
}

/** Goes on with what the session opens. */
async function enter(): Promise<void> {
  await loadSession();
  if (session.state === 'signed_out') throw new ApiError(401, 'not_kept', null);
}

/** The session is open while this is asked, so the other tabs have to know whose it is. */
async function offerPasskey(): Promise<void> {
  try {
    await recognise();
  } catch {
    // It says what is wrong.
    return enter();
  }
  await show('offer');
}

async function show(next: typeof step.value): Promise<void> {
  [step.value, failure.value, code.value, tried.value] = [next, null, '', false];
  await nextTick();
  heading.value?.focus();
}

/** Only after `run`: the field takes nothing before. */
async function askForCode(): Promise<void> {
  code.value = '';
  await nextTick();
  page.value?.querySelector<HTMLElement>('.code input')?.focus();
}

let timer: ReturnType<typeof setTimeout> | undefined;
onUnmounted(() => clearTimeout(timer));

const send = () =>
  run('code', async () => {
    await auth.sendCode(email.value.trim());
    [mayResend.value, resent.value] = [false, step.value === 'code'];
    clearTimeout(timer);
    timer = setTimeout(() => (mayResend.value = true), PAUSE);
    await show('code');
  });

async function ask(): Promise<void> {
  tried.value = true;
  if (missing.value) return;
  await send();
  if (step.value === 'code') await askForCode();
}

async function redeem(): Promise<void> {
  await run('code', async () => {
    await auth.redeemCode(email.value.trim(), code.value);
    if (canUsePasskeys && !passkeyHere()) await offerPasskey();
    else await enter();
  });
  if (failure.value) await askForCode();
}

const usePasskey = () =>
  run('passkey', async () => {
    await signInWithPasskey();
    await enter();
  });

const setUp = () =>
  run('passkey', async () => {
    await setUpPasskey();
    await enter();
  });

const later = () =>
  run('code', async () => {
    rememberPasskey('later');
    await enter();
  });
</script>

<template>
  <div ref="page" class="sign-in">
    <WeatherChart class="chart" />
    <main>
      <p class="brand"><BrandMark />{{ t('app.name') }}</p>
      <div class="step">
        <h1 ref="heading" tabindex="-1">{{ t(`signIn.${part}.title`) }}</h1>
        <CoarNotice v-if="problem" role="alert" :variant="failure instanceof NoPasskey ? 'info' : 'error'">
          {{ problem }}
          <a v-if="refusal === 'second_factor'" :href="providerPage()">{{ t('signIn.toProvider') }}</a>
        </CoarNotice>
        <p class="lead">{{ t(`signIn.${part}.text`, { email: email.trim() }) }}</p>

        <template v-if="step === 'start'">
          <template v-for="(way, index) in ways" :key="way">
            <CoarDivider v-if="index">{{ t('signIn.or') }}</CoarDivider>
            <CoarButton v-if="way === 'passkey'" :variant="index ? 'secondary' : 'primary'" size="l" full-width icon-start="fingerprint-pattern" :loading="running === 'passkey'" @click="usePasskey">{{ t('signIn.passkey') }}</CoarButton>
            <form v-else novalidate @submit.prevent="ask">
              <CoarFormField :label="t('signIn.email')" :error="tried && missing ? t('signIn.emailMissing') : undefined">
                <CoarTextInput v-model="email" type="email" name="email" autocomplete="email" size="l" :maxlength="320" />
              </CoarFormField>
              <CoarButton type="submit" :variant="index ? 'secondary' : 'primary'" size="l" full-width icon-start="mail" :loading="running === 'code'">{{ t('signIn.send') }}</CoarButton>
            </form>
          </template>
          <p class="other"><a :href="providerPage()">{{ t('signIn.elsewhere') }}</a></p>
        </template>

        <template v-else-if="step === 'code'">
          <CoarFormField class="code" :label="t('signIn.code.label')">
            <CoarOtpInput v-model="code" name="code" :length="DIGITS" size="l" :disabled="running !== null" @complete="redeem" />
          </CoarFormField>
          <p class="muted" role="status">{{ t(resent ? 'signIn.code.sentAgain' : 'signIn.code.nothing') }}</p>
          <div class="row">
            <CoarButton variant="secondary" size="s" :disabled="!mayResend" @click="ask">{{ t('signIn.code.again') }}</CoarButton>
            <CoarButton variant="ghost" size="s" @click="show('start')">{{ t('signIn.code.other') }}</CoarButton>
          </div>
        </template>

        <template v-else>
          <CoarButton size="l" full-width icon-start="fingerprint-pattern" :loading="running === 'passkey'" @click="setUp">{{ t('signIn.offer.action') }}</CoarButton>
          <CoarButton variant="ghost" size="l" full-width :disabled="running !== null" @click="later">{{ t('signIn.offer.later') }}</CoarButton>
        </template>
      </div>
      <p class="language">
        <CoarButton variant="ghost" size="s" :lang="language === 'de' ? 'en' : 'de'" @click="setLanguage(language === 'de' ? 'en' : 'de')">{{ language === 'de' ? 'English' : 'Deutsch' }}</CoarButton>
      </p>
    </main>
  </div>
</template>

<style scoped>
.sign-in {
  display: grid;
  grid-template-columns: minmax(400px, 5fr) 7fr;
  height: 100dvh;
}

.chart {
  order: 1;
  min-height: 0;
}

main {
  display: grid;
  grid-template: auto 1fr auto / minmax(0, 1fr);
  overflow-y: auto;
  padding: 24px clamp(24px, 5vw, 72px);
}

.brand {
  display: flex;
  align-items: center;
  gap: 8px;
  font: 620 19px/1 var(--coar-font-family-title);
  letter-spacing: -0.01em;
}

.step,
form {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 16px;
}

.step {
  align-self: center;
  width: 100%;
  max-width: 380px;
  padding: 32px 0;
}

h1 {
  font-size: 34px;
}

.lead {
  color: var(--coar-text-neutral-secondary);
  overflow-wrap: anywhere;
  text-wrap: pretty;
}

.other,
.language {
  font-size: 14px;
}

.language {
  margin-left: -12px;
}

@media (max-width: 860px) {
  .sign-in {
    grid-template: clamp(120px, 26dvh, 260px) minmax(0, 1fr) / minmax(0, 1fr);
  }

  .chart {
    order: 0;
  }

  .step {
    align-self: start;
  }
}
</style>
