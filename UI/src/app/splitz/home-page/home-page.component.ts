import { NgTemplateOutlet } from '@angular/common';
import { Component, OnInit } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { androidAppUrl } from '../../shared/android-app';
import { IconComponent } from '../../shared/icon.component';
import { ReceiptComponent } from '../../shared/receipt.component';
import { TileComponent } from '../../shared/tile.component';
import { SplitzService } from '../services/splitz.service';
import { ExpenseCategory } from '../splitz.model';

@Component({
  selector: 'app-home-page',
  imports: [IconComponent, NgTemplateOutlet, ReceiptComponent, RouterLink, TileComponent],
  templateUrl: './home-page.component.html'
})
export class HomePageComponent implements OnInit {
  readonly androidAppUrl = androidAppUrl;
  readonly travel = ExpenseCategory.Travel;

  // The picture, with the hotel for 12,400 on the receipt: that minus a quarter of all four, 19,800, is the 7,450 to get back
  readonly expenses = [
    { name: 'Dinner at the shack', paidBy: 'Meera', amount: '₹3,860.00', category: ExpenseCategory.Food },
    { name: 'Scooter rental', paidBy: 'Kabir', amount: '₹2,400.00', category: ExpenseCategory.Transportation },
    { name: 'Fuel', paidBy: 'Dev', amount: '₹1,140.00', category: ExpenseCategory.Transportation }
  ];

  // What other apps keep for their paid plan. Only what Splitzy has today
  readonly found = [
    { name: 'Dinner at the shack', paidBy: 'Meera paid ₹3,860.00', category: ExpenseCategory.Food },
    { name: 'Farewell dinner', paidBy: 'You paid ₹2,150.00', category: ExpenseCategory.Food }
  ];
  readonly months = [
    { name: 'Jul', height: 38 }, { name: 'Aug', height: 56 }, { name: 'Sep', height: 30 },
    { name: 'Oct', height: 70 }, { name: 'Nov', height: 48 }, { name: 'Dec', height: 92 }
  ];

  // The spec checks them against categorizeExpense. Not called here: its library would be in the first download
  readonly typed = [
    { text: 'Pizza night', name: 'Food', category: ExpenseCategory.Food },
    { text: 'Petrol', name: 'Transportation', category: ExpenseCategory.Transportation },
    { text: 'Electricity bill', name: 'Utilities', category: ExpenseCategory.Utilities }
  ];

  readonly basics = [
    { title: 'Split it your way', text: 'Equally or by exact amounts, also when several people paid.', icon: 'users' },
    { title: 'Exact to the paisa', text: 'Every split adds up, so nobody is left owing ₹0.01.', icon: 'circle-check' },
    { title: 'Nothing gets lost', text: 'See who changed what, and bring back a deleted expense.', icon: 'refresh-cw' },
    { title: 'Everyone is in', text: 'Share a link in your group chat, or add friends by email before they sign up.', icon: 'link' },
    { title: 'Polite reminders', text: 'Send a reminder by email, with the exact amount owed.', icon: 'bell' },
    { title: 'Built-in calculator', text: 'In the Android app: add up the bill right where you enter the amount.', icon: 'plus' }
  ] as const;

  constructor(private router: Router, private splitzService: SplitzService) { }

  ngOnInit(): void {
    if (this.splitzService.isLoggedIn()) this.router.navigateByUrl('/dashboard', { replaceUrl: true });
  }
}
