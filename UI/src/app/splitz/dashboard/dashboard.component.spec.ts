import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { throwError } from 'rxjs';
import { SplitzService } from '../services/splitz.service';
import { DashboardComponent } from './dashboard.component';

describe('DashboardComponent', () => {
  let component: DashboardComponent;
  let fixture: ComponentFixture<DashboardComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [DashboardComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(DashboardComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('shows why the API refused a reminder', () => {
    const service = TestBed.inject(SplitzService);
    const message = 'You already reminded this person in the last 24 hours';
    spyOn(service, 'sendReminder').and.returnValue(throwError(() => ({ status: 400, error: { success: false, message } })));
    const show = spyOn(service, 'show');

    component.sendReminder(2, 30);

    expect(show).toHaveBeenCalledWith(message, 'error');
  });
});
