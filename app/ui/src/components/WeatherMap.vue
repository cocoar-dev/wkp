<script setup lang="ts">
/** The map with stations. `CoarMap` shows a list of points on a finished map; this one is drawn in the colours of the app. */
import { CoarButton } from '@cocoar/vue-ui';
import type { Feature, FeatureCollection } from 'geojson';
import { AttributionControl, type GeoJSONSource, LngLatBounds, Map as Chart, Marker, type PointLike, setWorkerUrl } from 'maplibre-gl';
import workerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?url';
import 'maplibre-gl/dist/maplibre-gl.css';
import { computed, onBeforeUnmount, onMounted, ref, useTemplateRef, watch } from 'vue';
import type { Position } from '../api/contracts';
import { circle } from '../domain/circle';
import { useText } from '../i18n';
import { SPOT_LAYERS, chartStyle, notChosen } from '../map/chart-style';
import { RATIO, drawLabel } from '../map/labels';
import { currentTones } from '../map/tones';
import { dark } from '../preferences';
import { session } from '../session';
import StateMessage from './StateMessage.vue';

/** `hit` has its name beside it, `more` fits as well, `gap` lacks a value and `other` is only there to compare. */
export interface Spot extends Position {
  id: string;
  name: string;
  value?: string;
  as: 'hit' | 'more' | 'gap' | 'other';
}

const props = withDefaults(
  defineProps<{
    label: string;
    spots: Spot[];
    selected?: string | null;
    center?: (Position & { name?: string }) | null;
    /** Draws a circle around the center. */
    radiusKm?: number;
    /** Draws a line from the center to every spot: whose values speak for it. */
    spokes?: boolean;
    /** Part of a page that scrolls: the map leaves the wheel and a single finger to the page. */
    embedded?: boolean;
  }>(),
  { selected: null, center: null, radiusKm: 0 },
);
const emit = defineEmits<{ select: [id: string] }>();

const { t, language } = useText();
const box = useTemplateRef('box');
const failed = ref(false);
let map: Chart | undefined;
let tone = currentTones();
let here: Marker | undefined;
let chosen: Marker | undefined;
let resized: ResizeObserver | undefined;
/** Whoever moved the map keeps the view, until the question is about somewhere else. */
let moved = false;

setWorkerUrl(workerUrl);

const words = ({ name, value }: Spot) => (value ? `${name}  ${value}` : name);
const around = computed(() => (props.center && props.radiusKm ? circle(props.center, props.radiusKm) : null));
const collection = (features: Feature[]): FeatureCollection => ({ type: 'FeatureCollection', features });
const points = computed(() =>
  collection(
    props.spots.map((spot, rank) => ({
      type: 'Feature',
      // The best results come first and get the room for their names.
      properties: { id: spot.id, as: spot.as, rank, label: words(spot) },
      geometry: { type: 'Point', coordinates: [spot.lon, spot.lat] },
    })),
  ),
);
const lines = computed(() => {
  const all: number[][][] = around.value ? [around.value] : [];
  const { center } = props;
  if (center && props.spokes) all.push(...props.spots.map(({ lat, lon }) => [[center.lon, center.lat], [lon, lat]]));
  return collection(all.map((coordinates) => ({ type: 'Feature', properties: {}, geometry: { type: 'LineString', coordinates } })));
});

function mark(): void {
  here?.remove();
  chosen?.remove();
  here = chosen = undefined;
  if (!map) return;
  // Built from nodes: the names are data of others and must not become markup.
  if (props.center) {
    const element = document.createElement('div');
    element.className = props.spokes ? 'here over' : 'here';
    element.append(document.createElement('i'));
    if (props.center.name) element.appendChild(document.createElement('span')).textContent = props.center.name;
    here = new Marker({ element, anchor: props.spokes ? 'bottom' : 'left', offset: props.spokes ? [0, 9] : [-9, 0] }).setLngLat([props.center.lon, props.center.lat]).addTo(map);
  }
  if (map.getLayer('names')) map.setFilter('names', notChosen(props.selected));
  const spot = props.spots.find((s) => s.id === props.selected);
  if (!spot) return;
  const element = document.createElement('div');
  element.className = 'chosen';
  element.textContent = words(spot);
  chosen = new Marker({ element, anchor: 'bottom', offset: [0, -9] }).setLngLat([spot.lon, spot.lat]).addTo(map);
}

function renew(): void {
  if (!map) return;
  map.getSource<GeoJSONSource>('spots')?.setData(points.value);
  map.getSource<GeoJSONSource>('lines')?.setData(lines.value);
  mark();
}

/** Shows all that is asked for. */
function frame(animate: boolean): void {
  if (!map || moved) return;
  const bounds = new LngLatBounds();
  for (const point of around.value ?? []) bounds.extend(point);
  if (!around.value) {
    const meant = props.spots.filter((s) => s.as !== 'other');
    for (const { lat, lon } of meant.length ? meant : props.spots) bounds.extend([lon, lat]);
    if (props.center) bounds.extend([props.center.lon, props.center.lat]);
  }
  const room = Math.min(box.value!.clientWidth, box.value!.clientHeight);
  if (!bounds.isEmpty() && room > 0) map.fitBounds(bounds, { padding: Math.min(56, room / 7), maxZoom: props.spokes ? 12.5 : 10, animate, duration: 500 });
}

const style = () => chartStyle(session.me!.map, tone, language.value, points.value, lines.value, props.selected);

/** The spot at a point of the map. A finger is less exact than a pointer. */
function spotAt({ x, y }: { x: number; y: number }, reach: number): string | null {
  const area: [PointLike, PointLike] = [[x - reach, y - reach], [x + reach, y + reach]];
  const layers = SPOT_LAYERS.filter((layer) => map!.getLayer(layer));
  const [hit] = layers.length ? map!.queryRenderedFeatures(area, { layers }) : [];
  return hit ? String(hit.properties.id) : null;
}

function zoom(by: 1 | -1): void {
  moved = true;
  map?.easeTo({ zoom: map.getZoom() + by, duration: 250 });
}

onMounted(() => {
  try {
    map = new Chart({
      container: box.value!,
      style: style(),
      center: props.center ? [props.center.lon, props.center.lat] : [12, 48],
      zoom: 3,
      maxZoom: 14,
      attributionControl: false,
      dragRotate: false,
      pitchWithRotate: false,
      touchPitch: false,
      cooperativeGestures: props.embedded,
      fadeDuration: 0,
      locale: {
        'Map.Title': props.label,
        'CooperativeGesturesHandler.WindowsHelpText': t('map.wheel', { key: t('map.ctrl') }),
        'CooperativeGesturesHandler.MacHelpText': t('map.wheel', { key: '⌘' }),
        'CooperativeGesturesHandler.MobileHelpText': t('map.fingers'),
      },
    });
  } catch {
    // Without WebGL there is no map. The lists next to it still have everything.
    failed.value = true;
    return;
  }
  const chart = map;
  chart.touchZoomRotate.disableRotation();
  chart.keyboard.disableRotation();
  chart.addControl(new AttributionControl({ compact: false }), 'bottom-right');
  chart.setMissingStyleImageResolver(async (label) => {
    const drawn = await drawLabel(label, tone);
    if (map && !chart.hasImage(label)) chart.addImage(label, drawn, { pixelRatio: RATIO });
  });
  // What arrived while the style was loading is not in it.
  chart.on('style.load', renew);
  chart.on('movestart', (event) => {
    if (event.originalEvent) moved = true;
  });
  chart.on('click', (event) => {
    const id = spotAt(event.point, matchMedia('(pointer: coarse)').matches ? 10 : 3);
    if (id) emit('select', id);
  });
  chart.on('mousemove', (event) => {
    chart.getCanvas().style.cursor = spotAt(event.point, 0) ? 'pointer' : '';
  });
  mark();
  resized = new ResizeObserver(() => {
    map?.resize();
    frame(false);
  });
  resized.observe(box.value!);
});
onBeforeUnmount(() => {
  resized?.disconnect();
  map?.remove();
  map = undefined;
});

watch(() => [props.center?.lat, props.center?.lon, props.radiusKm], () => (moved = false));
watch([points, lines], () => {
  renew();
  frame(true);
});
watch(() => props.selected, () => {
  mark();
  const spot = props.spots.find((s) => s.id === props.selected);
  // Until somebody moves the map, all of them are in view.
  if (map && moved && spot && !map.getBounds().contains([spot.lon, spot.lat])) map.easeTo({ center: [spot.lon, spot.lat] });
});
watch([dark, language], () => {
  // After the page has its other colours.
  requestAnimationFrame(() => {
    tone = currentTones();
    map?.setStyle(style(), { diff: false });
  });
});
</script>

<template>
  <div class="map">
    <StateMessage v-if="failed" icon="map" :title="t('map.failed.title')" :text="t('map.failed.text')" />
    <template v-else>
      <div ref="box" class="box" />
      <div class="zoom" :class="{ embedded }">
        <CoarButton variant="secondary" size="s" icon-start="plus" :aria-label="t('map.zoomIn')" @click="zoom(1)" />
        <CoarButton variant="secondary" size="s" icon-start="minus" :aria-label="t('map.zoomOut')" @click="zoom(-1)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
/* The parts of the map have z-indexes of their own. They must not cover menus. */
.map { position: relative; isolation: isolate; height: 100%; background: var(--chart-land); }
.box { position: absolute; inset: 0; }
.map :deep(.maplibregl-canvas:focus-visible) { outline: var(--coar-focus-width) solid var(--coar-focus-color); outline-offset: calc(var(--coar-focus-width) * -1); }
.zoom { position: absolute; z-index: 2; right: 12px; bottom: 32px; display: grid; gap: 6px; }
.zoom > * { --coar-background-neutral-secondary: var(--coar-background-neutral-primary); filter: drop-shadow(0 1px 3px rgb(27 42 74 / 25%)); }
/* A finger zooms by itself, and a small map has no room to spare. */
@media (pointer: coarse) { .zoom.embedded { display: none; } }
.map :deep(.here) { z-index: 1; display: flex; align-items: center; gap: 5px; pointer-events: none; }
.map :deep(.here.over) { flex-direction: column-reverse; }
.map :deep(.here i) { width: 18px; height: 18px; border: 5px solid var(--coar-background-accent-primary); border-radius: 50%; background: var(--chart-paper); }
.map :deep(.here span), .map :deep(.chosen) { padding: 3px 10px 4px; border-radius: var(--coar-button-radius); background: var(--chart-paper); color: var(--coar-text-accent-primary); font: 620 14px/1.2 var(--coar-font-family-title); white-space: nowrap; }
.map :deep(.chosen) { z-index: 2; background: var(--chart-ink); color: var(--chart-paper); font-family: var(--coar-body-base-family); pointer-events: none; }
</style>
