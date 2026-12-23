import { HttpInterceptorFn } from '@angular/common/http';
import { timeout, catchError, throwError } from 'rxjs';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { ApiAvailabilityService, FILLS_PAGE } from '../splitz/services/api-availability.service';

// 10 second timeout for API requests
const REQUEST_TIMEOUT = 10000;
/** The API's answers about this request or person: the page, or the end of the session, says what they mean */
const REFUSALS = [400, 401, 403, 404];

/** The outermost interceptor, so it sees how a request ended, also after a token refresh and the second try. */
export const timeoutInterceptor: HttpInterceptorFn = (req, next) => {
  const apiAvailabilityService = inject(ApiAvailabilityService);
  const router = inject(Router);
  const page = router.url;
  const fillsPage = req.context.get(FILLS_PAGE);
  if (fillsPage) apiAvailabilityService.setApiAvailable(); // a new try

  return next(req).pipe(
    timeout(REQUEST_TIMEOUT),
    catchError((error: any) => {
      // Not when the person has gone to another page meanwhile
      if (fillsPage && router.url === page && !REFUSALS.includes(error.status)) apiAvailabilityService.setApiUnavailable();
      return throwError(() => error);
    })
  );
};
