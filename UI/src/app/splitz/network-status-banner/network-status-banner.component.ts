import { Component, OnInit, OnDestroy, signal } from '@angular/core';

@Component({
  selector: 'app-network-status-banner',
  imports: [],
  templateUrl: './network-status-banner.component.html',
  styleUrl: './network-status-banner.component.css',
})
export class NetworkStatusBannerComponent implements OnInit, OnDestroy {

  /** null: nothing to say. "Back online" is only said after having been offline. */
  readonly state = signal<'online' | 'offline' | null>(navigator.onLine ? null : 'offline');

  private timer: any;

  ngOnInit(): void {
    window.addEventListener('online', this.handleOnline);
    window.addEventListener('offline', this.handleOffline);
  }

  ngOnDestroy(): void {
    window.removeEventListener('online', this.handleOnline);
    window.removeEventListener('offline', this.handleOffline);
    clearTimeout(this.timer);
  }

  private handleOnline = () => {
    clearTimeout(this.timer);
    this.state.set('online');
    this.timer = setTimeout(() => this.state.set(null), 3000);
  };

  private handleOffline = () => {
    clearTimeout(this.timer);
    this.state.set('offline');
  };
}
