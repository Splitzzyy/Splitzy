import { Component, EventEmitter, Input, Output, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { IdempotencyKeys } from '../../utils/idempotency.util';

@Component({
  selector: 'app-group-modal',
  standalone: true,
  imports: [FormsModule, CommonModule],
  templateUrl: './group-modal.component.html',
  styleUrls: ['./group-modal.component.css']
})
export class GroupModalComponent implements OnInit {
  /** The parent is saving; it closes the form once that worked, so a failure keeps what was typed. */
  @Input() saving = false;
  @Output() close = new EventEmitter<void>();
  @Output() save = new EventEmitter<any>();

  groupName: string = '';
  userEmails: string[] = [''];
  spltizService: any;
  private readonly idempotencyKeys = new IdempotencyKeys();

  ngOnInit() {
    // Initialize with empty email field
  }

  addEmailField(): void {
    this.userEmails.push('');
  }

  removeEmailField(index: number): void {
    if (this.userEmails.length > 1) {
      this.userEmails.splice(index, 1);
    }
  }
  trackByIndex(index: number): number {
    return index;
  }

  isValid(): boolean {
    // Validate group name is not empty
    if (this.groupName.trim() === '' || this.groupName.trim().length > 100) {
      return false;
    }

    // Validate at least one email is provided and valid
    const validEmails = this.userEmails.filter(email => {
      return email.trim() !== '' && this.isValidEmail(email);
    });

    return validEmails.length > 0;
  }

  isValidEmail(email: string): boolean {
    const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
    return emailRegex.test(email.trim());
  }

  saveGroup(): void {
    if (this.saving) return;
    if (!this.isValid()) {
      // alert('Please enter a valid group name and at least one valid email');
      this.spltizService.show('Please enter a valid group name and at least one valid email');
      return;
    }
    const validEmails = this.userEmails
      .map(email => email.trim())
      .filter(email => email !== '' && this.isValidEmail(email));

    const groupData = {
      groupName: this.groupName.trim(),
      userEmails: validEmails
    };
    this.save.emit(this.idempotencyKeys.addTo(groupData));
  }

  closeModal(): void {
    if (this.saving) return; // the answer would close, or unlock, the form opened next
    this.close.emit();
  }

  getEmailError(index: number): string {
    const email = this.userEmails[index];
    if (email.trim() === '') {
      return '';
    }
    if (!this.isValidEmail(email)) {
      return 'Invalid email format';
    }
    return '';
  }
}
