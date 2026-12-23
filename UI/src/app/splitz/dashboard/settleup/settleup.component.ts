import { Component, Input, Output, EventEmitter, OnInit } from '@angular/core';

import { FormsModule } from '@angular/forms';
import { SettleUpRequest } from '../../splitz.model';
import { Idempotent, IdempotencyKeys } from '../../utils/idempotency.util';

interface Member {
  memberId: number;
  memberName: string;
  memberEmail?: string;
}


@Component({
  selector: 'app-settleup',
  imports: [
    FormsModule
],
  templateUrl: './settleup.component.html',
  styleUrl: './settleup.component.css',
})
export class SettleupComponent implements OnInit {

  @Input() groupId!: number;
  @Input() members: Member[] = [];
  @Input() currentUserId?: string;
  /** The parent is saving; it closes the form once that worked, so a failure keeps what was typed. */
  @Input() saving = false;
  @Output() close = new EventEmitter<void>();
  @Output() save = new EventEmitter<Idempotent<SettleUpRequest>>();

  settleUpData: SettleUpRequest = {
    groupId: 0,
    paidByUserId: 0,
    paidToUserId: 0,
    amount: 0
  };

  errorMessage: string = '';
  private readonly idempotencyKeys = new IdempotencyKeys();

  ngOnInit() {
    this.settleUpData.groupId = this.groupId;
    if (this.currentUserId) {
      this.settleUpData.paidByUserId = parseInt(this.currentUserId);
    }
  }

  get filteredReceivers(): Member[] {
    return this.members.filter(m => m.memberId != this.settleUpData.paidByUserId);
  }

  getPayerName(): string {
    return this.members.find(m => m.memberId == this.settleUpData.paidByUserId)?.memberName || '';
  }

  getReceiverName(): string {
    return this.members.find(m => m.memberId == this.settleUpData.paidToUserId)?.memberName || '';
  }

  isFormValid(): boolean {
    return !!(
      this.settleUpData.paidByUserId &&
      this.settleUpData.paidToUserId &&
      this.settleUpData.amount > 0 &&
      this.settleUpData.paidByUserId != this.settleUpData.paidToUserId
    );
  }

  onSubmit() {
    if (this.saving) return;
    this.errorMessage = '';

    if (!this.isFormValid()) {
      this.errorMessage = 'Please fill all fields correctly';
      return;
    }

    if (this.settleUpData.paidByUserId == this.settleUpData.paidToUserId) {
      this.errorMessage = 'Payer and receiver cannot be the same person';
      return;
    }

    // The selects turn the ids into strings: the same payment must keep its key
    const { paidByUserId, paidToUserId } = this.settleUpData;
    this.save.emit(this.idempotencyKeys.addTo(
      { ...this.settleUpData, paidByUserId: Number(paidByUserId), paidToUserId: Number(paidToUserId) }));
  }

  onClose() {
    if (this.saving) return; // the answer would close, or unlock, the form opened next
    this.close.emit();
  }
}
