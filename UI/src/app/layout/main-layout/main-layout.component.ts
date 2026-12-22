import { Component, OnInit } from '@angular/core';
import { RouterModule, Router } from '@angular/router';

import { SplitzService } from '../../splitz/services/splitz.service';
import { LoaderComponent } from '../../splitz/loader/loader.component';
import { environment } from '../../../environments/environment';
import { TokenRefreshService } from '../../splitz/services/token-refresh.service';

@Component({
  selector: 'app-main-layout',
  imports: [
    RouterModule,
    LoaderComponent
],
  templateUrl: './main-layout.component.html',
  styleUrl: './main-layout.component.css'
})
export class MainLayoutComponent implements OnInit {
  userId: string | null = null;
  userName: string | null = null;
  userEmail: string | null = null;
  token: string | null = null;
  showLoader: boolean = true;
  showProfileMenu = false;

  constructor(
    private router: Router,
    private splitzService: SplitzService,
    private tokenRefreshService: TokenRefreshService
  ) {
  }

  ngOnInit(): void {
    this.userId = localStorage.getItem('userId');
    this.userName = localStorage.getItem('userName');
    this.userEmail = localStorage.getItem('userEmail');
    this.token = this.splitzService.getToken();
    this.checkAuthStatus();
  }
  checkAuthStatus() {
    if (environment.bypassAuthOnLocalhost && this.isLocalhost()) {
      this.showLoader = false;
      const localUserId = localStorage.getItem('userId') || '1';
      this.splitzService.setUserId(Number(localUserId));
      try { this.splitzService.setToken(''); } catch { }
      this.userId = localUserId;
      this.token = '';
    if (this.userId && !this.token) {
      console.log('userId present but no token. Attempting to refresh token from refresh_token cookie...');
      this.tokenRefreshService.refreshTokenManually().subscribe({
        next: (response: any) => {
          if (response.accessToken) {
            this.splitzService.setToken(response.accessToken);
            this.token = response.accessToken;
            this.showLoader = false;
            this.router.navigateByUrl('/dashboard', { replaceUrl: true });
          }
        },
        error: (error: any) => {
          console.error('Token refresh failed:', error);
          this.showLoader = false;
          this.router.navigate(['/home']);
        }
      });
      return;
    }
      this.router.navigateByUrl('/dashboard', { replaceUrl: true });
      return;
    }

    if (this.userId && this.token) {
      this.showLoader = false;
      this.router.navigateByUrl('/dashboard', { replaceUrl: true });
      return;
    }

  }

  isLocalhost(): boolean {
    try {
      const host = window?.location?.hostname || '';
      return host === 'localhost' || host === '127.0.0.1' || host === '::1';
    } catch {
      return false;
    }
  }

  logout() {
    this.splitzService.logout();
  }
openProfileMenu() {
  this.showProfileMenu = true;
}

closeProfileMenu() {
  this.showProfileMenu = false;
}

getUserInitials(): string {
  if (!this.userName) return '?';
  const names = this.userName.trim().split(' ');
  if (names.length >= 2) {
    return (names[0][0] + names[names.length - 1][0]).toUpperCase();
  }
  return names[0][0].toUpperCase();
}
}
