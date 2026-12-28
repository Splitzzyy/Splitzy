import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LegalPageComponent } from './legal-page.component';

/** Says what the code does. Whoever changes what is stored, sent or logged changes this page and its date too. */
@Component({
  selector: 'app-privacy',
  imports: [LegalPageComponent, RouterLink],
  templateUrl: './privacy.component.html'
})
export class PrivacyComponent { }
