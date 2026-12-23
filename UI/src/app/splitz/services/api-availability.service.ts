import { Injectable } from '@angular/core';
import { BehaviorSubject, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';

export interface ApiStatus {
  isAvailable: boolean;
  error?: string;
}

@Injectable({
  providedIn: 'root'
})
export class ApiAvailabilityService {
  private apiStatusSubject = new BehaviorSubject<ApiStatus>({ isAvailable: true });
  public apiStatus$ = this.apiStatusSubject.asObservable();

  // APIs to exclude from unavailability check
  private excludedEndpoints = [
    environment.endpoints.LOGIN,
    environment.endpoints.LOGOUT,
    environment.endpoints.REFRESH,
    environment.endpoints.REGISTER,
    environment.endpoints.FORGOTPASS,
    environment.endpoints.SETUPPASS,
    environment.endpoints.VERIFY_EMAIL,
    environment.endpoints.RESEND_VERIFICATION,
    environment.endpoints.GOOGLELOGIN,
    environment.endpoints.DASHBOARD, // asked for by the frame on every page; the sidebar, Home and Groups offer to try again
    '/api/User/', // the profile page shows its own errors and keeps what was typed
    '/api/Settleup/', // so does the settle-up form
  ];

  /**
   * Check if an endpoint is excluded from unavailability handling
   */
  isExcludedEndpoint(url: string): boolean {
    return this.excludedEndpoints.some(endpoint => url.includes(endpoint));
  }

  /**
   * Set API availability status
   */
  setApiUnavailable(error: string): void {
    this.apiStatusSubject.next({
      isAvailable: false,
      error
    });
  }

  /**
   * Set API availability to available
   */
  setApiAvailable(): void {
    this.apiStatusSubject.next({
      isAvailable: true
    });
  }

  /**
   * Get current API status as observable
   */
  getApiStatus(): Observable<ApiStatus> {
    return this.apiStatus$;
  }
}
