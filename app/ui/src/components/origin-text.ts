import { type AnyOrigin, isMeasured } from '../domain/origins';
import { readable } from '../domain/names';
import { useText } from '../i18n';
import { sourceName } from '../session';

/** Where a value is from, in words. */
export function useOriginText() {
  const { t, counted, number, moment } = useText();

  const name = (origin: AnyOrigin) => {
    const point = isMeasured(origin) ? origin.station : origin.name;
    return origin.kind === 'grid' || !point ? t('origin.grid') : readable(point);
  };

  /** How far away it is, and how much higher or lower. */
  function situation(origin: { distanceKm: number; elevationDifference?: number; elevationAdjusted?: boolean }): string {
    const { distanceKm, elevationDifference: higher } = origin;
    const parts = [distanceKm ? t('origin.away', { distance: number(distanceKm, distanceKm < 10 ? 1 : 0) }) : t('origin.here')];
    if (origin.elevationAdjusted) parts.push(t('origin.adjusted'));
    else if (higher) parts.push(t(higher > 0 ? 'origin.higher' : 'origin.lower', { metres: number(Math.abs(higher)) }));
    return parts.join(', ');
  }

  const age = (origin: AnyOrigin) =>
    isMeasured(origin) ? counted('origin.years', origin.years, { from: origin.fromYear, until: origin.untilYear }) : t('origin.issued', { time: moment(origin.issuedAt) });

  return { name, situation, age, line: (origin: AnyOrigin) => `${sourceName(origin.source)}, ${situation(origin)}. ${age(origin)}.` };
}
