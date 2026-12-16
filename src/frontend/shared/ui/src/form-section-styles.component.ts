import { ChangeDetectionStrategy, Component, ViewEncapsulation } from '@angular/core';

@Component({
  selector: 'ib-form-section-styles',
  standalone: true,
  template: '',
  styleUrls: [
    '../styles/ui-kit-layer-order.css',
    '../styles/ib-page-heading.css',
    '../styles/ib-panel.css',
    '../styles/ib-form-section.css',
    '../styles/ib-controls.css',
    '../styles/ib-segmented.css',
    '../styles/ib-table.css',
    '../styles/ib-overlays.css',
    '../styles/ib-command-palette.css',
    '../styles/ib-record-picker.css',
  ],
  encapsulation: ViewEncapsulation.None,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { hidden: '', 'aria-hidden': 'true' },
})
export class FormSectionStylesComponent {}
