FIX DU LIEU THUC TE TREN MAN HINH CHINH STAFF

CACH AP DUNG
1. Giai nen ZIP vao thu muc goc cua solution Parking-System.
2. Chon ghi de cac file trung ten.
3. Build lai solution va chay ung dung.

CAC SO LIEU DUOC THAY THE
- Khach hang: dem Customer chua bi xoa mem.
- Xe dang do: dem Vehicle duy nhat co ParkingRegistration dang Active/CheckedIn va chua CheckOut.
- Cho trong: dem ParkingSlot co Status = Available.
- Doanh thu ca hien tai: tong Payment.Amount co ShiftID la ca ma Staff dang CheckedIn.

CAP NHAT DU LIEU
Trang chu tu tai so lieu khi Staff mo trang. Co nut Lam moi; dong thoi tu tai lai khi co su kien check-in/check-out, thay doi slot, thay doi khach hang hoac cap nhat ca truc.

LUU Y DATABASE
Patch nay dung Payment.ShiftID da duoc them boi Migration_PaymentShiftRevenue.sql trong ban fix doanh thu ca truoc. Neu chua chay migration do, hay chay migration truoc khi chay ung dung. Patch nay khong tao migration SQL moi.

GHI CHU
- Doanh thu hien thi la doanh thu cua ca dang truc cua nhan vien dang dang nhap, khong phai tong doanh thu toan bai.
- Cac so lieu khach hang, xe dang do va cho trong la so lieu toan bai.
- Admin khong co cac the thong ke so nay trong Home.razor ban hien tai, nen patch nay chi thay cac so fix cung trong dashboard Staff.
- Moi truong tao patch khong co .NET SDK nen chua the chay dotnet build; can build lai tren may cua ban.
