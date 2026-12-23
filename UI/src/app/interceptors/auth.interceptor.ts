import { inject } from '@angular/core';
import { HttpInterceptorFn, HttpErrorResponse } from '@angular/common/http';
import { throwError, catchError, switchMap } from 'rxjs';
import { TokenRefreshService } from '../splitz/services/token-refresh.service';
import { TokenStorageService } from '../splitz/services/token-storage.service';
import { ApiAvailabilityService } from '../splitz/services/api-availability.service';

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const tokenStorageService = inject(TokenStorageService);
  const tokenRefreshService = inject(TokenRefreshService);
  const apiAvailabilityService = inject(ApiAvailabilityService);
  
  const token = tokenStorageService.getToken();
  let headers: { [key: string]: string } = {};

  if (!(req.body instanceof FormData) && !req.headers.has('Content-Type')) {
    headers['Content-Type'] = 'application/json';
  }

  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  if (Object.keys(headers).length > 0) {
    req = req.clone({ setHeaders: headers, withCredentials: true });
  }

  return next(req).pipe(
    catchError((error: HttpErrorResponse) => {
      // Handle 5xx errors (Service Unavailable, etc.) - except for excluded endpoints
      if (error.status >= 500 && !apiAvailabilityService.isExcludedEndpoint(req.url)) {
        console.error(`Server error ${error.status} for endpoint: ${req.url}`);
        const errorMessage = error.error?.message || `Server error: ${error.status} ${error.statusText}`;
        apiAvailabilityService.setApiUnavailable(errorMessage);
        return throwError(() => error);
      }

      // Handle 401 Unauthorized responses
      // (change-password: see TokenRefreshService.replaceSession; login, google-login and verify (a new password with a link):
      // no session to refresh, and the refresh's error would hide the reason)
      if (error.status === 401 && !req.url.includes('/logout') && !req.url.includes('/refresh') && !req.url.includes('/change-password') && !req.url.endsWith('login') && !req.url.endsWith('/verify')) {
        console.log('Received 401 Unauthorized, attempting token refresh...');
        
        // Try to refresh the token. TokenRefreshService ends the session if the refresh is rejected; any other
        // failure, also of the retried request, only fails this request
        return tokenRefreshService.refreshTokenManually(token).pipe(
          switchMap(response => {
            if (response.accessToken) {
              // Update token in storage
              tokenStorageService.setToken(response.accessToken);
              console.log('Token refreshed successfully, retrying original request...');
              
              // Retry the original request with new token
              let retryReq = req.clone({
                setHeaders: {
                  Authorization: `Bearer ${response.accessToken}`,
                },
                withCredentials: true
              });
              
              return next(retryReq);
            }
            
            return throwError(() => error);
          }),
        );
      }

      return throwError(() => error);
    })
  );
};