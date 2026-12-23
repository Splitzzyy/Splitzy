import { HttpContextToken } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { BehaviorSubject, Observable } from 'rxjs';

/**
 * True on a request without which a page has nothing to show. Only when such a request fails, the "isn't responding" page
 * replaces the open one. Everything else, above all saving, shows its own error where it was started.
 */
export const FILLS_PAGE = new HttpContextToken(() => false);

export interface ApiStatus {
  isAvailable: boolean;
}

@Injectable({
  providedIn: 'root'
})
export class ApiAvailabilityService {
  private apiStatusSubject = new BehaviorSubject<ApiStatus>({ isAvailable: true });
  public apiStatus$ = this.apiStatusSubject.asObservable();

  /**
   * Set API availability status
   */
  setApiUnavailable(): void {
    this.apiStatusSubject.next({
      isAvailable: false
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
