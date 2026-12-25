import { CoarIconMapSource } from '@cocoar/vue-ui';
import type { Condition } from './api/contracts';

/** Line icons of Lucide (ISC): the signs of the weather, and what the components do not have themselves. */
const files = import.meta.glob<string>(
  '/node_modules/lucide-static/icons/{ban,circle-help,cloud,cloud-fog,cloud-hail,cloud-lightning,cloud-rain,cloud-snow,cloud-sun,compass,database,droplet,fingerprint-pattern,history,list,mail,map,map-pin,mountain,pencil,sun,undo-2,wind}.svg',
  { eager: true, query: '?raw', import: 'default' },
);

export const iconSource = new CoarIconMapSource(
  Object.fromEntries(
    Object.entries(files).map(([path, svg]) => [path.slice(path.lastIndexOf('/') + 1, -'.svg'.length), svg.replace(/<!--.*?-->\s*/s, '').replace('stroke-width="2"', 'stroke-width="1.75"')]),
  ),
);

const signs: Record<Condition, string> = {
  clear: 'sun', partly_cloudy: 'cloud-sun', cloudy: 'cloud', fog: 'cloud-fog', rain: 'cloud-rain', sleet: 'cloud-hail', snow: 'cloud-snow', thunderstorm: 'cloud-lightning',
};
export const conditionSign = (condition: Condition | undefined): string => (condition && signs[condition]) ?? 'circle-help';
