import { Component, EventEmitter, Input, Output, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { SplitzService } from '../../services/splitz.service';
import { OcrService } from '../../services/ocr.service';
import { ExpenseCategory, ExpensePayment, SplitMember } from '../../splitz.model';
import { categorizeExpense } from '../../utils/expense-categorizer.util';
import { isSplitTotalAccepted, MAX_AMOUNT, roundToPaise, splitEqually, toPaise } from '../../utils/split-amounts.util';

@Component({
  selector: 'app-expense-modal',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './expense-modal.component.html',
  styleUrls: ['./expense-modal.component.css']
})
export class ExpenseModalComponent implements OnInit {
  @Input() groupId!: number;
  @Input() members: any[] = [];
  @Input() currentUserId!: number;
  @Input() addOrEdit: 'Add' | 'Edit' | null = null;
  @Input() expenseId: number | null = null;
  /** The parent is saving; it closes the form once that worked, so a failure keeps what was typed. */
  @Input() saving = false;
  @Output() close = new EventEmitter<void>();
  @Output() save = new EventEmitter<any>();
  @Output() edit = new EventEmitter<any>();

  amount: number = 0;
  description: string = '';
  paidBy: number | null = null;
  /** Several payers, each with an amount (#189); off means paidBy paid it all. */
  multiplePayers = false;
  /** The API accepts several payers; until it says so only one payer can be picked. */
  multiplePayersSupported = false;
  /** What each member paid, by member id, while multiplePayers is on. */
  paidAmounts: Record<number, number> = {};
  splitMembers: SplitMember[] = [];
  selectAllChecked: boolean = false;
  isUnequalSplit: boolean = false;
  isScanning: boolean = false;
  selectedCategory: ExpenseCategory = ExpenseCategory.Uncategorized;

  private categoryDebounceTimer: any = null;
  private isManualCategory: boolean = false;
  /** The last expense sent, with its key: saving it again unchanged after a lost answer must not add it twice. */
  private lastSent = { body: '', idempotencyKey: '' };

  ExpenseCategory = ExpenseCategory;
  categoryList = Object.entries(ExpenseCategory)
    .filter(([, value]) => typeof value === 'number')
    .map(([key, value]) => ({ label: key, value: value as ExpenseCategory }));

  constructor(
    private splitzService: SplitzService,
    private ocrService: OcrService
  ) { }

  ngOnInit() {
    this.splitMembers = this.members.map(member => ({
      name: member.memberName || member.name || 'Unknown',
      avatarLetter: (member.memberName || member.name || 'Unknown').charAt(0).toUpperCase(),
      isSelected: false,
      id: member.memberId || member.id,
      amount: 0,
      customAmount: 0
    }));

    if (this.currentUserId) {
      this.paidBy = this.currentUserId;
    }

    this.splitzService.supportsMultiplePayers().subscribe(supported => this.multiplePayersSupported = supported);

    if (this.addOrEdit === 'Edit' && this.expenseId) {
      this.splitzService.onGetExpenseDetails(this.expenseId).subscribe({
        next: (response) => {
          if (response.success) {
            this.expenseId = response.data.expenseId;
            this.description = response.data.name;
            this.amount = response.data.amount;
            this.paidBy = response.data.paidBy.userId;
            const payments: ExpensePayment[] = response.data.payments ?? [];
            if (payments.length > 1) {
              this.multiplePayers = true;
              this.paidAmounts = Object.fromEntries(this.splitMembers.map(m =>
                [m.id, payments.find(p => p.userId === m.id)?.amount ?? 0]));
            }
            this.selectedCategory = response.data.category ?? ExpenseCategory.Uncategorized;
            this.isManualCategory = true; // ✅ Lock: preserve API category, typing won't override

            const splits = response.data.splits;
            const firstSplitAmount = splits[0]?.amount || 0;
            // Equal shares can differ by one paisa (extra paise go to the first shares)
            const isUnequal = splits.some((split: any) => Math.abs(toPaise(split.amount) - toPaise(firstSplitAmount)) > 1);

            this.isUnequalSplit = isUnequal;

            splits.forEach((split: any) => {
              const member = this.splitMembers.find(m => m.id === split.userId);
              if (member) {
                member.isSelected = true;
                member.amount = split.amount;
                if (this.isUnequalSplit) {
                  member.customAmount = split.amount;
                }
              }
            });

            this.selectAllChecked = this.splitMembers.every(m => m.isSelected);
          } else {
            this.splitzService.show(response.message, 'error');
          }
        },
        error: (error) => {
          console.error('Error Getting Expense Detail', error);
          this.splitzService.show(error.error?.message || 'Failed to fetch expense details', 'error');
        }
      });
    }
  }

  ngOnDestroy() {
    clearTimeout(this.categoryDebounceTimer); // ✅ Cleanup on modal destroy
  }

  // ✅ Fixed: removed the old === Uncategorized guard
  // Now re-detects every time description changes, unless user manually picked
  onDescriptionChange() {
    clearTimeout(this.categoryDebounceTimer);

    if (!this.description?.trim()) {
      // Description cleared → reset everything
      this.isManualCategory = false;
      this.selectedCategory = ExpenseCategory.Uncategorized;
      return;
    }

    if (this.isManualCategory) return; // User picked manually → don't override

    this.categoryDebounceTimer = setTimeout(() => {
      this.selectedCategory = categorizeExpense(this.description); // ✅ Always re-detect
    }, 300);
  }

  // ✅ User manually changed dropdown → lock auto-detect
  onCategoryChange() {
    this.isManualCategory = true;
  }

  getSplitAmount(member: SplitMember): number {
    if (!member.isSelected) return 0;

    if (this.isUnequalSplit) {
      return member.customAmount || 0;
    } else {
      const selectedMembers = this.splitMembers.filter(m => m.isSelected);
      return splitEqually(this.amount, selectedMembers.length)[selectedMembers.indexOf(member)];
    }
  }

  setSplitMode(isUnequal: boolean) {
    if (this.isUnequalSplit === isUnequal) return;

    this.isUnequalSplit = isUnequal;

    if (this.isUnequalSplit) {
      this.initializeUnequalSplit();
    } else {
      this.splitMembers.forEach(member => member.customAmount = 0);
    }
  }

  initializeUnequalSplit() {
    const selectedMembers = this.splitMembers.filter(m => m.isSelected);
    if (selectedMembers.length === 0 || this.amount === 0) return;

    const shares = splitEqually(this.amount, selectedMembers.length);
    selectedMembers.forEach((member, i) => member.customAmount = shares[i]);
  }

  toggleSelectAll() {
    this.splitMembers.forEach(member => member.isSelected = this.selectAllChecked);
    this.onMemberToggle();
  }

  onAmountChange() {
    if (this.isUnequalSplit && this.amount > 0) {
      const selectedCount = this.splitMembers.filter(m => m.isSelected).length;
      if (selectedCount > 0) this.initializeUnequalSplit();
    }
  }

  onMemberToggle() {
    this.selectAllChecked = this.splitMembers.every(m => m.isSelected);

    if (this.isUnequalSplit && this.amount > 0) {
      const selectedCount = this.splitMembers.filter(m => m.isSelected).length;
      if (selectedCount > 0) {
        this.initializeUnequalSplit();
      } else {
        this.splitMembers.forEach(m => m.customAmount = 0);
      }
    }
  }

  onCustomAmountChange(member: SplitMember) {
    const totalCustomAmount = this.getTotalCustomAmount();
    if (totalCustomAmount > this.amount) {
      const otherAmounts = this.splitMembers
        .filter(m => m.isSelected && m.id !== member.id)
        .reduce((sum, m) => sum + (m.customAmount || 0), 0);
      member.customAmount = Math.max(0, roundToPaise(this.amount - otherAmounts));
    }

    if (member.customAmount && member.customAmount < 0) {
      member.customAmount = 0;
    }
  }

  getTotalCustomAmount(): number {
    // Summed in paise: adding rupee floats drifts (0.1 + 0.2 !== 0.3)
    const paise = this.splitMembers
      .filter(m => m.isSelected)
      .reduce((sum, m) => sum + toPaise(m.customAmount || 0), 0);
    return paise / 100;
  }

  getRemainingAmount(): number {
    return (toPaise(this.amount) - toPaise(this.getTotalCustomAmount())) / 100;
  }

  isSplitValid(): boolean {
    if (!this.isUnequalSplit) return true;
    return isSplitTotalAccepted(this.amount, this.splitMembers.filter(m => m.isSelected).map(m => m.customAmount || 0));
  }

  /** Starts from the current payer paying it all; turning it off goes back to that single payer. */
  setMultiplePayers(on: boolean) {
    this.multiplePayers = on;
    if (on) {
      this.paidAmounts = Object.fromEntries(
        this.splitMembers.map(m => [m.id, m.id === this.paidBy ? roundToPaise(this.amount) : 0]));
    }
  }

  /** Members who paid something, in member order. */
  private enteredPayments(): ExpensePayment[] {
    return this.splitMembers
      .map(m => ({ userId: m.id, amount: roundToPaise(this.paidAmounts[m.id] || 0) }))
      .filter(p => p.amount !== 0);
  }

  /** Amount still to assign to payers: negative when the payments go over the total. In paise, no float drift. */
  getPaymentsRemaining(): number {
    const paid = this.enteredPayments().reduce((sum, p) => sum + toPaise(p.amount), 0);
    return (toPaise(this.amount) - paid) / 100;
  }

  isPaymentsValid(): boolean {
    if (!this.multiplePayers) return this.paidBy !== null;
    const payments = this.enteredPayments();
    return payments.length > 0 && payments.every(p => p.amount > 0) && this.getPaymentsRemaining() === 0;
  }

  isValid(): boolean {
    const basicValid =
      this.amount > 0 &&
      this.amount <= MAX_AMOUNT &&
      this.description.trim() !== '' &&
      this.description.length <= 255 &&
      this.splitMembers.some(m => m.isSelected);

    return basicValid && this.isPaymentsValid() && this.isSplitValid();
  }

  saveExpense() {
    if (this.saving || !this.isValid()) return;

    // Always sent: the API refuses (409) an edit without payments of an expense that has several payers
    const payments = this.multiplePayers
      ? this.enteredPayments()
      : [{ userId: this.paidBy!, amount: roundToPaise(this.amount) }];

    const expense = {
      groupId: this.groupId,
      amount: roundToPaise(this.amount),
      name: this.description,
      // Keep the primary payer while they still paid something, so editing other fields doesn't change "Paid by"
      paidByUserId: payments.some(p => p.userId === this.paidBy) ? this.paidBy! : payments[0].userId,
      payments,
      category: this.selectedCategory,
      splitDetails: this.splitMembers
        .filter(m => m.isSelected)
        .map(m => ({
          userId: m.id,
          amount: roundToPaise(this.getSplitAmount(m))
        }))
    };

    if (this.addOrEdit === 'Add') {
      const body = JSON.stringify(expense);
      if (body !== this.lastSent.body) {
        // Not randomUUID(): that needs HTTPS
        this.lastSent = { body, idempotencyKey: crypto.getRandomValues(new Uint32Array(4)).join('-') };
      }
      this.save.emit({ ...expense, idempotencyKey: this.lastSent.idempotencyKey });
    } else {
      this.edit.emit({ ...expense, expenseId: this.expenseId });
    }
  }

  closeModal() {
    if (this.saving) return; // the answer would close, or unlock, the form opened next
    this.close.emit();
  }

  getAvatarColor(letter: string): string {
    const colors: { [key: string]: string } = {
      'A': 'linear-gradient(135deg, #ef4444 0%, #dc2626 100%)',
      'B': 'linear-gradient(135deg, #f59e0b 0%, #d97706 100%)',
      'C': 'linear-gradient(135deg, #10b981 0%, #059669 100%)',
      'D': 'linear-gradient(135deg, #3b82f6 0%, #2563eb 100%)',
      'E': 'linear-gradient(135deg, #8b5cf6 0%, #7c3aed 100%)',
      'F': 'linear-gradient(135deg, #ec4899 0%, #db2777 100%)',
      'G': 'linear-gradient(135deg, #14b8a6 0%, #0d9488 100%)',
      'H': 'linear-gradient(135deg, #f97316 0%, #ea580c 100%)',
      'S': 'linear-gradient(135deg, #06b6d4 0%, #0891b2 100%)',
    };
    return colors[letter] || 'linear-gradient(135deg, #6b7280 0%, #4b5563 100%)';
  }

  triggerScan() {
    const fileInput = document.getElementById('receiptInput') as HTMLInputElement;
    if (fileInput) fileInput.click();
  }

  async onFileSelected(event: any) {
    const file = event.target.files[0];
    if (!file) return;

    this.isScanning = true;
    this.splitzService.show('Scanning receipt... Please wait.', 'info');

    try {
      const result = await this.ocrService.recognizeImage(file);

      if (result.amount) {
        this.amount = result.amount;
        this.splitzService.show(`Found amount: ₹${result.amount}`, 'success');
      } else {
        this.splitzService.show('Could not detect amount automatically', 'info');
      }

      if (result.date) {
        console.log('Detected Date:', result.date);
      }

      if (result.merchantName) {
        this.description = result.merchantName;
        this.onDescriptionChange(); // ✅ Trigger auto-categorize after OCR sets description
      } else if (!this.description) {
        this.description = 'Scanned Receipt';
      }

    } catch (error) {
      console.error('OCR Error', error);
      this.splitzService.show('Failed to scan receipt', 'error');
    } finally {
      this.isScanning = false;
      event.target.value = '';
    }
  }
}