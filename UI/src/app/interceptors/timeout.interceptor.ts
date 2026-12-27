import { HttpInterceptorFn } from '@angular/common/http';
import { timeout, catchError, throwError } from 'rxjs';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { environment } from '../../environments/environment';
import { ApiAvailabilityService, FILLS_PAGE } from '../splitz/services/api-availability.service';

/**
 * A change gets longer: the API may finish it after the app has given up, and waits up to 10 seconds itself for a
 * repeat. Not renewing the session: every other request waits for that.
 */
const READ_TIMEOUT = 10_000;
const WRITE_TIMEOUT = 30_000;
/** The API's answers about this request or person: the page, or the end of the session, says what they mean */
const REFUSALS = [400, 401, 403, 404, 409, 422, 429];

/** The outermost interceptor, so it sees how a request ended, also after a token refresh and the second try. */
export const timeoutInterceptor: HttpInterceptorFn = (req, next) => {
  const apiAvailabilityService = inject(ApiAvailabilityService);
  const router = inject(Router);
  const page = router.url;
  const fillsPage = req.context.get(FILLS_PAGE);
  if (fillsPage) apiAvailabilityService.setApiAvailable(); // a new try

  return next(req).pipe(
    timeout(req.method === 'GET' || req.url.endsWith(environment.endpoints.REFRESH) ? READ_TIMEOUT : WRITE_TIMEOUT),
    catchError((error: any) => {
      // Not when the person has gone to another page meanwhile
      if (fillsPage && router.url === page && !REFUSALS.includes(error.status)) apiAvailabilityService.setApiUnavailable();
      return throwError(() => error);
    })
  );
};
