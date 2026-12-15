import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { RecentactivityComponent } from './recentactivity.component';

describe('RecentactivityComponent', () => {
  let component: RecentactivityComponent;
  let fixture: ComponentFixture<RecentactivityComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [RecentactivityComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(RecentactivityComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
