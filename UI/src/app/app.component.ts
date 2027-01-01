import { Component, afterEveryRender, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { NewAddressNoticeComponent } from './shared/new-address-notice.component';
import { ThemeService } from './shared/theme.service';
import { ToastComponent } from './splitz/toast/toast.component';
import { NetworkStatusBannerComponent } from "./splitz/network-status-banner/network-status-banner.component";
import { ApiAvailabilityService } from './splitz/services/api-availability.service';
import { ServiceUnavailableComponent } from './splitz/service-unavailable/service-unavailable.component';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, ToastComponent, NetworkStatusBannerComponent, NewAddressNoticeComponent, ServiceUnavailableComponent],
  standalone: true,
  templateUrl: './app.component.html'
})
export class AppComponent {
  private readonly api = inject(ApiAvailabilityService);
  private readonly status = toSignal(this.api.getApiStatus(), { requireSync: true });
  readonly showUnavailable = signal(false);

  constructor() {
    inject(ThemeService); // from the start: it follows the device
    // Older versions queued offline requests here, with their tokens and passwords, and never sent them
    try {
      indexedDB.deleteDatabase('offline-db');
    } catch (error) {
      console.warn('No access to IndexedDB', error); // blocked by the browser: the app must still start
    }

    // A form open over a page that can't load keeps what was typed: the page is replaced when the form is closed
    afterEveryRender(() => this.showUnavailable.set(!this.status().isAvailable && !document.querySelector('dialog:modal')));
    // Another page may be able to load
    inject(Router).events.pipe(filter(event => event instanceof NavigationEnd), takeUntilDestroyed())
      .subscribe(() => this.api.setApiAvailable());
  }
}
