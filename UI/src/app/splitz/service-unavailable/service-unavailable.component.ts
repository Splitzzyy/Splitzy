import { Component, inject } from '@angular/core';
import { IconComponent } from '../../shared/icon.component';
import { MessagePageComponent } from '../../shared/message-page.component';
import { ApiAvailabilityService } from '../services/api-availability.service';

/** Instead of a page that can't load its data, see FILLS_PAGE. */
@Component({
  selector: 'app-service-unavailable',
  imports: [IconComponent, MessagePageComponent],
  templateUrl: './service-unavailable.component.html'
})
export class ServiceUnavailableComponent {
  private readonly apiAvailabilityService = inject(ApiAvailabilityService);

  /** The page is built again at the same address, and loads its data. No reload of the browser: offline that would leave the app. */
  retry(): void {
    this.apiAvailabilityService.setApiAvailable();
  }
}
