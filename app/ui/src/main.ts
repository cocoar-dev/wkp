import '@fontsource-variable/besley/index.css';
import '@fontsource-variable/hanken-grotesk/index.css';
import { CoarIconPlugin, CoarOverlayPlugin } from '@cocoar/vue-ui';
import '@cocoar/vue-ui/styles';
import { createApp } from 'vue';
import App from './App.vue';
import { createLocalization } from './i18n';
import { iconSource } from './icons';
import { applyPreferences } from './preferences';
import { router } from './router';
import { loadSession } from './session';
// The Theme Editor of the library writes this file from theme.json. Never edit it, `pnpm theme` does.
import './coar-theme--wkp.css';
import './style.css';

applyPreferences();
void loadSession();
createApp(App).use(createLocalization()).use(CoarIconPlugin, { sources: [{ key: 'signs', source: iconSource }] }).use(CoarOverlayPlugin).use(router).mount('#app');
if (import.meta.env.MODE === 'theme') void import('./theme-editor').then(({ openThemeEditor }) => openThemeEditor());
