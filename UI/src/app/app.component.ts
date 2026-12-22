import { Component, OnInit, signal } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { ToastComponent } from './splitz/toast/toast.component';
import { NetworkStatusBannerComponent } from "./splitz/network-status-banner/network-status-banner.component";
import { TokenRefreshService } from './splitz/services/token-refresh.service';
import { ApiAvailabilityService } from './splitz/services/api-availability.service';
import { ServiceUnavailableComponent } from './splitz/service-unavailable/service-unavailable.component';
import { CommonModule } from '@angular/common';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, ToastComponent, NetworkStatusBannerComponent, ServiceUnavailableComponent, CommonModule],
  standalone: true,
  templateUrl: './app.component.html',
  styleUrl: './app.component.css'
})
export class AppComponent implements OnInit {
  isApiAvailable = signal<boolean>(true);

  constructor(
    private tokenRefreshService: TokenRefreshService,
    private apiAvailabilityService: ApiAvailabilityService
  ) {
    console.log('[APP] constructor');
    // Older versions queued offline requests here, with their tokens and passwords, and never sent them
    indexedDB.deleteDatabase('offline-db');
  }

  ngOnInit(): void {
    console.log('[APP] ngOnInit');

    // Monitor API availability status
    this.apiAvailabilityService.getApiStatus().subscribe(status => {
      this.isApiAvailable.set(status.isAvailable);
    });
  }
}

