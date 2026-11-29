import tseslint from 'typescript-eslint';

export default tseslint.config(
  { ignores: ['dist/**', 'src/app/api/generated/**'] },
  { files: ['src/**/*.ts'], extends: tseslint.configs.recommended },
);
