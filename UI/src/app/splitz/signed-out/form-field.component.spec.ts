import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FormFieldComponent } from './form-field.component';
import { emailField } from './forms.util';

describe('FormFieldComponent', () => {
  let fixture: ComponentFixture<FormFieldComponent>;
  const input = () => fixture.nativeElement.querySelector('input') as HTMLInputElement;
  const note = () => { fixture.detectChanges(); return fixture.nativeElement.querySelector('p').textContent; };
  const fire = (type: string, on: EventTarget = document.body) => on.dispatchEvent(new Event(type, { bubbles: type !== 'blur' }));

  beforeEach(() => {
    fixture = TestBed.createComponent(FormFieldComponent);
    for (const [name, value] of Object.entries({ control: emailField(), name: 'email', label: 'Email', autocomplete: 'email' })) {
      fixture.componentRef.setInput(name, value);
    }
    fixture.detectChanges();
  });

  for (const [value, problem] of [['', 'Enter your email.'], ['ann', 'Enter a full email address, like name@example.com.'], ['a'.repeat(139) + '@example.com', 'Use at most 150 characters.']]) {
    it(`says what is wrong with "${value}" once the press that left the field has ended`, () => {
      input().value = value;
      fire('input', input());
      for (const end of ['mouseup', 'dragend']) {
        fixture.componentInstance.control.markAsUntouched();
        fire('mousedown');
        fire('blur', input());
        expect(note()).withContext('nothing moves during the press').toBe('');
        fire(end);
        expect(note()).withContext(end).toBe(problem);
      }
    });

    it(`says at once what is wrong with "${value}" when it is left with Tab`, () => {
      input().value = value;
      fire('input', input());
      fire('mousedown'); // into the field; the mouse is let go where the page can't see it
      fire('keydown', input());
      fire('blur', input());
      expect(note()).toBe(problem);
    });
  }

  it('a press somewhere else does not blame a field nobody was in', () => {
    fire('mousedown');
    fire('mouseup');
    expect(note()).toBe('');
  });

  it('keeps an error on the page during the next press', () => {
    fire('blur', input());
    fire('mousedown');
    expect(note()).toBe('Enter your email.');
  });
});
