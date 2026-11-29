import type { CapacitorConfig } from '@capacitor/cli';

const config: CapacitorConfig = {
  appId: 'dev.bbasket.t03',
  appName: 'bBasket T03',
  webDir: 'dist/mobile/browser',
  server: { hostname: 'localhost', androidScheme: 'https', cleartext: false },
};

export default config;
