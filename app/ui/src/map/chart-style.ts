import type { FeatureCollection } from 'geojson';
import type { ExpressionSpecification, FilterSpecification, LayerSpecification, StyleSpecification } from 'maplibre-gl';
import type { MapSettings } from '../api/contracts';
import type { Language } from '../i18n';
import type { Tone } from './tones';

/** The layers that take a click. */
export const SPOT_LAYERS = ['names', 'hit', 'gap'] as const;

/** The name of the chosen one gives way to a sign of its own. */
export const notChosen = (id: string | null): FilterSpecification => ['all', ['==', ['get', 'as'], 'hit'], ['!=', ['get', 'id'], id ?? '']];

/** A quiet weather chart: land, water, borders and few names. It reads tiles in the schema of OpenMapTiles. */
export function chartStyle(settings: MapSettings, tone: Tone, language: Language, spots: FeatureCollection, lines: FeatureCollection, chosen: string | null): StyleSpecification {
  const from = (layer: string) => ({ source: 'world', 'source-layer': layer });
  const name: ExpressionSpecification = ['coalesce', ['get', `name:${language}`], ['get', 'name']];
  const words = { 'text-color': tone('text'), 'text-halo-color': tone('halo'), 'text-halo-width': 1.3 };
  const as = (kind: string): FilterSpecification => ['==', ['get', 'as'], kind];
  const labels: LayerSpecification[] = [
    { id: 'towns', type: 'symbol', ...from('place'), minzoom: 6, filter: ['match', ['get', 'class'], ['city', 'town'], true, false], layout: { 'text-field': name, 'text-font': ['Noto Sans Regular'], 'text-size': 11, 'symbol-sort-key': ['get', 'rank'] }, paint: words },
    { id: 'countries', type: 'symbol', ...from('place'), maxzoom: 7, filter: ['==', ['get', 'class'], 'country'], layout: { 'text-field': name, 'text-font': ['Noto Sans Regular'], 'text-size': 11, 'text-transform': 'uppercase', 'text-letter-spacing': 0.12, 'text-max-width': 7 }, paint: words },
  ];
  return {
    version: 8,
    ...(settings.glyphsUrl ? { glyphs: settings.glyphsUrl } : {}),
    sources: { world: { type: 'vector', url: settings.tilesUrl }, spots: { type: 'geojson', data: spots }, lines: { type: 'geojson', data: lines } },
    layers: [
      { id: 'land', type: 'background', paint: { 'background-color': tone('land') } },
      { id: 'water', type: 'fill', ...from('water'), paint: { 'fill-color': tone('water') } },
      { id: 'shore', type: 'line', ...from('water'), paint: { 'line-color': tone('shore'), 'line-width': 0.8 } },
      { id: 'border', type: 'line', ...from('boundary'), filter: ['all', ['==', ['get', 'admin_level'], 2], ['!=', ['get', 'maritime'], 1]], paint: { 'line-color': tone('border'), 'line-width': 1 } },
      // Without letters from the settings the map has no names of its own.
      ...(settings.glyphsUrl ? labels : []),
      { id: 'lines', type: 'line', source: 'lines', paint: { 'line-color': tone('ink'), 'line-width': 1.3, 'line-opacity': 0.55 } },
      { id: 'other', type: 'circle', source: 'spots', filter: as('other'), paint: { 'circle-radius': 2.2, 'circle-color': tone('ink'), 'circle-opacity': 0.28 } },
      { id: 'gap', type: 'circle', source: 'spots', filter: as('gap'), paint: { 'circle-radius': 3.6, 'circle-color': tone('paper'), 'circle-stroke-color': tone('ink'), 'circle-stroke-width': 1.2, 'circle-stroke-opacity': 0.6 } },
      { id: 'more', type: 'circle', source: 'spots', filter: as('more'), paint: { 'circle-radius': 3, 'circle-color': tone('ink'), 'circle-opacity': 0.7 } },
      { id: 'hit', type: 'circle', source: 'spots', filter: as('hit'), paint: { 'circle-radius': 5, 'circle-color': tone('ink'), 'circle-stroke-color': tone('paper'), 'circle-stroke-width': 2 } },
      { id: 'names', type: 'symbol', source: 'spots', filter: notChosen(chosen), layout: { 'icon-image': ['get', 'label'], 'icon-anchor': 'left', 'icon-offset': [7, 0], 'symbol-sort-key': ['get', 'rank'], 'icon-padding': 3 } },
    ],
  };
}
