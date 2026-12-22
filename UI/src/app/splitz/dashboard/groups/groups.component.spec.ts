import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { GroupsComponent } from './groups.component';

describe('GroupsComponent', () => {
  let component: GroupsComponent;
  let fixture: ComponentFixture<GroupsComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [GroupsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(GroupsComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  // #232: only the creator may delete a group; an API without canDelete leaves the button as it was
  for (const [canDelete, shown] of [[true, true], [undefined, true], [false, false]] as const) {
    it(`${shown ? 'shows' : 'hides'} "Delete Group" when canDelete is ${canDelete}`, () => {
      component.groupData = { id: 1, name: 'Trip', balance: 0, canDelete };
      fixture.componentRef.changeDetectorRef.markForCheck();
      fixture.detectChanges();

      expect(fixture.nativeElement.textContent.includes('Add Member')).toBeTrue();
      expect(fixture.nativeElement.textContent.includes('Delete Group')).toBe(shown);
    });
  }
});
