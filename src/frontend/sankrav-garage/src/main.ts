import { bootstrapApplication } from '@angular/platform-browser';
import { App } from './app/app';
import { appConfig } from './app/app.config';

import { captureEntry } from './app/core/auth/identity-entry';

captureEntry();
void bootstrapApplication(App, appConfig);
