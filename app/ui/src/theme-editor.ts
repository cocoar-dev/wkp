import CoarThemeEditor, { type CoarThemeEditorTheme, useThemeEditorController } from '@cocoar/vue-ui/theme-editor';
import { createApp, h, nextTick } from 'vue';
import theme from './theme.json';

/** Reads and changes what the panel shows. */
export const editor = useThemeEditorController();

/** What the files of the theme hold: the state to go on with, and the styles the app loads. */
export const themeFiles = () => ({ theme: editor.getTheme(), css: editor.toCss('wkp') });

/** Puts the Theme Editor of the library on top of the app and keeps what is changed in it. */
export async function openThemeEditor(): Promise<void> {
  createApp({ render: () => h(CoarThemeEditor, { hideDarkToggle: true }) }).mount(document.body.appendChild(document.createElement('div')));
  editor.setTheme(theme as CoarThemeEditorTheme);
  // Showing the theme is no change of it.
  await nextTick();
  editor.onChange(({ source }) => source !== 'app' && import.meta.hot?.send('wkp:theme', themeFiles()));
}
