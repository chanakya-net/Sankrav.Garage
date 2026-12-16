import { Directive, inject } from '@angular/core';
import { NgControl } from '@angular/forms';

/**
 * Registration fields: letters turn to capitals as they are typed, in the form value itself (not only on
 * screen), so what is saved is what is shown. The caret stays where the person is typing.
 */
@Directive({
  selector: 'input[appUppercase]',
  host: {
    autocapitalize: 'characters',
    spellcheck: 'false',
    '(input)': 'onInput($event)',
  },
})
export class UppercaseInputDirective {
  private readonly control = inject(NgControl, { optional: true, self: true });

  protected onInput(event: Event): void {
    const element = event.target as HTMLInputElement;
    const upper = element.value.toLocaleUpperCase('en-IN');
    if (upper === element.value) {
      return;
    }
    const { selectionStart, selectionEnd } = element;
    element.value = upper;
    this.control?.control?.setValue(upper, { emitModelToViewChange: false });
    if (selectionStart !== null && selectionEnd !== null) {
      element.setSelectionRange(selectionStart, selectionEnd);
    }
  }
}
