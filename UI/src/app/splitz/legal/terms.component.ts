import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LegalPageComponent } from './legal-page.component';

@Component({
  selector: 'app-terms',
  imports: [LegalPageComponent, RouterLink],
  templateUrl: './terms.component.html'
})
export class TermsComponent { }
