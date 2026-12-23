import type { LookedAt } from '../domain/coordinates';
import { useText } from '../i18n';

/** Where a place is, in words. */
export function usePlaceText() {
  const { t, number } = useText();
  const coordinates = ({ lat, lon }: { lat: number; lon: number }) =>
    `${number(Math.abs(lat), 2)}° ${t(lat < 0 ? 'place.south' : 'place.north')}, ${number(Math.abs(lon), 2)}° ${t(lon < 0 ? 'place.west' : 'place.east')}`;
  return { coordinates, title: (place: LookedAt) => place.name ?? coordinates(place) };
}
