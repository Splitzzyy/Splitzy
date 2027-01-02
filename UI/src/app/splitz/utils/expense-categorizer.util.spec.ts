import { ExpenseCategory } from '../splitz.model';
import { categorizeExpense } from './expense-categorizer.util';

describe('categorizeExpense', () => {
  const examples: Partial<Record<keyof typeof ExpenseCategory, string[]>> = {
    Food: ['Dinner', 'Lunch at Saravana Bhavan', 'Tea and samosa', 'Zomato order', 'Groceries', 'Birthday cake', 'Beer', 'Milk', 'KFC', 'Mess bill',
      'Dinner bill', 'Food delivery', 'Dinner at hotel', 'Movie snacks', 'Water bottles', 'Steak',
      // Reported by the owner: these had no category
      'blinkit', 'panner', 'paneer', 'bread', 'sauce', 'sabji', 'oil', 'blinkit, panner, bread , sauce , sabji, oil', 'panner, bread, sauce, sabji, oil', 'Besan', 'Pepsi', 'Nashta'],
    Travel: ['Flight tickets to Goa', 'Hotel booking', 'Goa trip', 'Visa fee', 'Travel insurance', 'Homestay', 'Houseboat', 'Booking', 'Trek'],
    Utilities: ['Electricity bill', 'Wifi', 'Water bill', 'Gas cylinder', 'Bijli bill', 'Mobile recharge', 'Vi recharge', 'Society maintenance charges', 'Bill'],
    Entertainment: ['Movie', 'Movie tickets', 'Tickets for movie', 'Netflix subscription', 'Concert tickets', 'Prime Video', 'Steam game', 'Bowling', 'Badminton court', 'Chess', 'Museum tickets', 'Park'],
    Housing: ['Rent', 'House rent', 'Room rent', 'Maid', 'AC repair', 'AC', 'Washing machine', 'Maintenance', 'Kiraya', 'Detergent'],
    Healthcare: ['Pharmacy', 'Apollo pharmacy', 'Medicines', 'Doctor visit', 'Hospital bill', 'Vaccination', 'X-ray', 'Insurance', 'Crocin'],
    Shopping: ['Shopping', 'Amazon order', 'Jacket', 'T-shirt', 'Gym shoes', 'Laptop', 'Earbuds'],
    Transportation: ['Uber', 'Uber to airport', 'Airport cab', 'Bus ticket', 'Train tickets', 'Parking', 'Car rental', 'Car service', 'Bike service', 'Scooty rent',
      'Fastag recharge', 'Car insurance', 'School bus', 'Challan', 'Engine oil', 'Oil change'],
    Education: ['School fees', 'Books', 'Coaching', 'Exam fee', 'Library fine', 'Hostel fees', 'Xerox'],
    Personal: ['Haircut', 'Hair oil', 'Gym membership', 'Spa', 'Yoga class', 'Skincare', 'Soap', 'Dry cleaning'],
    Other: ['Gift for Riya', 'Birthday gift', 'Donation', 'Misc', 'Gift wrap', 'Shagun'],
    Uncategorized: ['', '   ', 'Riya', 'Party', 'Advance', 'Settlement', 'Kabir share', 'Kiran', 'Money', 'Goa', 'asdf', '123', '!?', 'खाना', 'Dinnerware']
  };
  for (const [category, names] of Object.entries(examples)) {
    it(category, () => {
      for (const name of names) expect(ExpenseCategory[categorizeExpense(name)]).withContext(name).toBe(category);
    });
  }

  it('does not mind capitals, punctuation and a typing mistake', () => {
    for (const [name, category] of [['DINNER!!', 'Food'], ['cab/taxi', 'Transportation'], ['Dinnr', 'Food'], ['Electrcity', 'Utilities'], ['Restaurent', 'Food'], ['Medcine', 'Healthcare']]) {
      expect(ExpenseCategory[categorizeExpense(name)]).withContext(name).toBe(category);
    }
  });
});
