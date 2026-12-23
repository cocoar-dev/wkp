<script setup lang="ts">
/** The sign of a station on a weather chart: a dot for the place and a wind barb. */
</script>

<template>
  <svg width="28" height="28" viewBox="0 0 32 32" aria-hidden="true">
    <path d="M11.500 20.500 25 6M25 6l-7.500-3M21 10.300l-7.500-3" />
    <circle cx="9" cy="23" r="4.600" />
  </svg>
</template>

<style scoped>
svg { display: block; flex: none; }
path { fill: none; stroke: var(--coar-background-accent-primary); stroke-width: 3.2; stroke-linecap: round; stroke-linejoin: round; }
circle { fill: var(--chart-ink); }
</style>
