/**
 * All 38 districts of Tamil Nadu with common search aliases (e.g. Trichy, Tuticorin, Kovai, Ooty)
 * for Select2-style filtering in delivery partner registration.
 */
export interface DistrictOption {
  value: string;
  label: string;
  keywords?: string;
}

export const TAMIL_NADU_DISTRICTS: readonly DistrictOption[] = [
  { value: "Ariyalur", label: "Ariyalur" },
  { value: "Chengalpattu", label: "Chengalpattu" },
  { value: "Chennai", label: "Chennai", keywords: "Madras" },
  { value: "Coimbatore", label: "Coimbatore", keywords: "Kovai" },
  { value: "Cuddalore", label: "Cuddalore" },
  { value: "Dharmapuri", label: "Dharmapuri" },
  { value: "Dindigul", label: "Dindigul" },
  { value: "Erode", label: "Erode" },
  { value: "Kallakurichi", label: "Kallakurichi" },
  { value: "Kancheepuram", label: "Kancheepuram", keywords: "Kanchipuram" },
  { value: "Kanniyakumari", label: "Kanniyakumari", keywords: "Kanyakumari Nagercoil" },
  { value: "Karur", label: "Karur" },
  { value: "Krishnagiri", label: "Krishnagiri", keywords: "Hosur" },
  { value: "Madurai", label: "Madurai" },
  { value: "Mayiladuthurai", label: "Mayiladuthurai" },
  { value: "Nagapattinam", label: "Nagapattinam" },
  { value: "Namakkal", label: "Namakkal" },
  { value: "Nilgiris", label: "Nilgiris", keywords: "Ooty Udhagamandalam Coonoor" },
  { value: "Perambalur", label: "Perambalur" },
  { value: "Pudukkottai", label: "Pudukkottai" },
  { value: "Ramanathapuram", label: "Ramanathapuram", keywords: "Ramnad" },
  { value: "Ranipet", label: "Ranipet" },
  { value: "Salem", label: "Salem" },
  { value: "Sivaganga", label: "Sivaganga", keywords: "Sivagangai Karaikudi" },
  { value: "Tenkasi", label: "Tenkasi" },
  { value: "Thanjavur", label: "Thanjavur", keywords: "Tanjore" },
  { value: "Theni", label: "Theni" },
  { value: "Thoothukudi", label: "Thoothukudi", keywords: "Tuticorin" },
  { value: "Tiruchirappalli", label: "Tiruchirappalli", keywords: "Trichy" },
  { value: "Tirunelveli", label: "Tirunelveli", keywords: "Nellai" },
  { value: "Tirupathur", label: "Tirupathur", keywords: "Tirupattur" },
  { value: "Tiruppur", label: "Tiruppur", keywords: "Tirupur" },
  { value: "Tiruvallur", label: "Tiruvallur", keywords: "Thiruvallur" },
  { value: "Tiruvannamalai", label: "Tiruvannamalai", keywords: "Thiruvannamalai" },
  { value: "Tiruvarur", label: "Tiruvarur", keywords: "Thiruvarur" },
  { value: "Vellore", label: "Vellore" },
  { value: "Viluppuram", label: "Viluppuram", keywords: "Villupuram" },
  { value: "Virudhunagar", label: "Virudhunagar", keywords: "Sivakasi" },
];
