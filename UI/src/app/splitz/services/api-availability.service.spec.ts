import { ApiAvailabilityService } from './api-availability.service';
import { environment } from '../../../environments/environment';

describe('ApiAvailabilityService', () => {
  // The page for an unavailable API would replace the form and what was typed in it
  it('leaves errors of the settle-up form and of its undo to the form', () => {
    const service = new ApiAvailabilityService();
    expect(service.isExcludedEndpoint(`${environment.apiBaseUrl}${environment.endpoints.SETTLEUP}`)).toBeTrue();
    expect(service.isExcludedEndpoint(`${environment.apiBaseUrl}/api/Settleup/5`)).toBeTrue();
    expect(service.isExcludedEndpoint(`${environment.apiBaseUrl}${environment.endpoints.GROUP}/1`)).toBeFalse();
  });
});
