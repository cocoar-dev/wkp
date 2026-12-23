import { type Ref, ref, shallowRef } from 'vue';

export interface Loaded<T> {
  data: Ref<T | null>;
  error: Ref<unknown>;
  loading: Ref<boolean>;
  reload: () => Promise<void>;
}

/** Loads data for a view. The answer to an earlier question never replaces the one to a later question. */
export function useLoad<T>(load: () => Promise<T>): Loaded<T> {
  const data = shallowRef<T | null>(null);
  const error = shallowRef<unknown>(null);
  const loading = ref(false);
  let latest = 0;
  async function reload(): Promise<void> {
    const mine = ++latest;
    loading.value = true;
    try {
      const result = await load();
      if (mine === latest) [data.value, error.value] = [result, null];
    } catch (reason) {
      if (mine === latest) error.value = reason;
    } finally {
      if (mine === latest) loading.value = false;
    }
  }
  return { data, error, loading, reload };
}
