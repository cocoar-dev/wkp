import { reactive } from 'vue';
import { api } from './api/client';
import { may } from './session';

/** What waits for a decision, for the numbers in the navigation. */
export const waiting = reactive({ reviews: 0, deliveries: 0 });

/** The numbers are an extra: without them the page works the same. */
export async function refreshWaiting(): Promise<void> {
  const [entries, intake, deliveries] = await Promise.all([
    may('edit') ? api.entries().catch(() => null) : null,
    may('publish') ? api.intake().catch(() => null) : null,
    may('publish') ? api.deliveries().catch(() => null) : null,
  ]);
  waiting.reviews = entries?.review ?? 0;
  waiting.deliveries = (intake ?? []).filter((i) => i.complete).length + (deliveries ?? []).filter((d) => d.status === 'checked' || d.status === 'blocked').length;
}
