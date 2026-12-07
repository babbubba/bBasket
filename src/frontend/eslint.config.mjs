import tseslint from 'typescript-eslint';

export default tseslint.config(
  { ignores: ['dist/**', 'src/app/api/generated/**'] },
  { files: ['src/**/*.ts'], extends: tseslint.configs.recommended },
  {
    // Equivalent of @angular-eslint/no-output-native without adding the package: an output named like a native DOM event
    // (select, toggle, change…) also receives the bubbling native event, so the parent handler gets an Event object.
    files: ['src/app/**/*.ts'],
    rules: {
      'no-restricted-syntax': ['error', {
        selector: "PropertyDefinition[value.callee.name='output'][key.name=/^(abort|animationend|beforeinput|blur|cancel|change|click|close|contextmenu|copy|cut|dblclick|drag|dragend|dragenter|dragleave|dragover|dragstart|drop|error|focus|focusin|focusout|input|invalid|keydown|keypress|keyup|load|mousedown|mouseenter|mouseleave|mousemove|mouseout|mouseover|mouseup|paste|pointerdown|pointerenter|pointerleave|pointermove|pointerup|reset|resize|scroll|search|select|selectionchange|submit|toggle|touchend|touchmove|touchstart|transitionend|wheel)$/]",
        message: 'Output named like a native DOM event: rename it (see @angular-eslint/no-output-native).',
      }],
    },
  },
);
