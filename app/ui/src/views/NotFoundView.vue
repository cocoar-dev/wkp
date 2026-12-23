<script setup lang="ts">
import { CoarButton } from '@cocoar/vue-ui';
import StateMessage from '../components/StateMessage.vue';
import { useText } from '../i18n';

const { t } = useText();
</script>

<template>
  <div class="page">
    <StateMessage icon="circle-help" :title="t('notFound.title')">
      <CoarButton :to="{ name: 'look' }">{{ t('notFound.action') }}</CoarButton>
    </StateMessage>
  </div>
</template>
