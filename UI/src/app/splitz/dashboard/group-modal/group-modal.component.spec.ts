import { GroupModalComponent } from './group-modal.component';

describe('GroupModalComponent', () => {
  let component: GroupModalComponent;

  beforeEach(() => {
    component = new GroupModalComponent();
    component.userEmails = ['a@example.com'];
  });

  it('requires a group name of at most 100 characters', () => {
    component.groupName = '   ';
    expect(component.isValid()).toBeFalse();

    component.groupName = 'x'.repeat(101);
    expect(component.isValid()).toBeFalse();

    component.groupName = 'x'.repeat(100);
    expect(component.isValid()).toBeTrue();
  });
});
