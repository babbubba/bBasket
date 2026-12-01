import { api, createUiClient, loadAccount, loadStack } from './ui-stack-client.mjs';

try {
  const [path, name] = process.argv.slice(2);
  const stack = await loadStack(path);
  const account = await loadAccount(stack, name);
  const client = createUiClient(stack);
  await client.request(`${api}/ready`);
  if (!await client.signIn(account)) {
    process.exitCode = 3;
  } else {
    const routes = ['receipts', 'spending/summary', 'catalog/products', 'contributions/price-sources', 'nutrition/captures'];
    if (name === 'a') routes.push('admin/ai/specialists', 'catalog/review/proposal-bundles');
    for (const route of routes) (await client.request(`${api}/${route}`)).json();
    console.log(`Account ${name.toUpperCase()}: accesso, workspace, capability e API verificati.`);
  }
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
