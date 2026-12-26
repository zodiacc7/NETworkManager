use crate::engine::{self, ScanConfig, ScanMode, TargetRule, UiEvent, OpenPortRecord, ProxyRecord};
use eframe::egui::{self, Align, Color32, FontData, FontDefinitions, FontFamily, Frame, Layout, RichText, Rounding, Stroke, Vec2};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc};
use std::thread;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Page { Dashboard, Scanner, Proxies, Results, Settings }
impl Page {
    fn title(self) -> &'static str { match self { Self::Dashboard=>"داشبورد", Self::Scanner=>"اسکنر شبکه", Self::Proxies=>"مانیتور پروکسی", Self::Results=>"نتایج اسکن", Self::Settings=>"تنظیمات" } }
    fn icon(self) -> &'static str { match self { Self::Dashboard=>"◫", Self::Scanner=>"⌕", Self::Proxies=>"◎", Self::Results=>"▤", Self::Settings=>"⚙" } }
}

pub struct NetworkManagerApp {
    page: Page, dark: bool, targets: String, ports: String, mode: usize,
    port_concurrency: usize, proxy_concurrency: usize, timeout: u64,
    running: bool, progress: u32, status: String, round: u32,
    checked: u64, total: u64, open_count: u64, proxy_count: u64, flapping: u64,
    open_ports: Vec<OpenPortRecord>, proxies: Vec<ProxyRecord>,
    receiver: Option<mpsc::Receiver<UiEvent>>, stop: Option<Arc<AtomicBool>>,
    search: String, toast: String,
}
impl NetworkManagerApp {
    pub fn new(cc: &eframe::CreationContext<'_>) -> Self {
        configure_fonts(&cc.egui_ctx);
        let mut style = (*cc.egui_ctx.style()).clone();
        style.visuals = egui::Visuals::dark();
        style.spacing.item_spacing = Vec2::new(12.0, 10.0);
        cc.egui_ctx.set_style(style);
        Self { page:Page::Dashboard, dark:true, targets:"1.1.1.1\n8.8.8.8".into(), ports:"22 80 443 1080 3128 8080 8888".into(), mode:0, port_concurrency:128, proxy_concurrency:64, timeout:1500, running:false, progress:0, status:"آماده برای شروع".into(), round:0, checked:0,total:0,open_count:0,proxy_count:0,flapping:0,open_ports:vec![],proxies:vec![],receiver:None,stop:None,search:String::new(),toast:String::new() }
    }
    fn start_scan(&mut self) {
        if self.targets.trim().is_empty() { self.toast="لطفاً حداقل یک IP یا دامنه وارد کنید.".into(); return; }
        if self.running { return; }
        self.open_ports.clear(); self.proxies.clear(); self.progress=0; self.checked=0; self.open_count=0; self.proxy_count=0; self.flapping=0;
        let mode = match self.mode { 1=>ScanMode::PortScanOnly, 2=>ScanMode::ProxyOnly, 3=>ScanMode::RecurringMonitor, _=>ScanMode::SmartPipeline };
        let cfg=ScanConfig { rules:vec![TargetRule{target_input:self.targets.clone(),ports_spec:self.ports.clone(),method_label:"Desktop egui".into()}],mode,recurring_interval_sec:10,recurring_max_rounds:0,port_concurrency:self.port_concurrency.clamp(4,1000),proxy_concurrency:self.proxy_concurrency.clamp(4,400),port_timeout_ms:self.timeout.clamp(100,60000),proxy_timeout_ms:3500,skip_ssh:true };
        let stop=Arc::new(AtomicBool::new(false)); let worker_stop=stop.clone(); let (tx,rx)=mpsc::channel();
        thread::spawn(move || engine::run_pipeline(cfg,worker_stop,tx));
        self.receiver=Some(rx); self.stop=Some(stop); self.running=true; self.status="اسکن در حال اجراست…".into(); self.toast="اسکن آغاز شد".into();
    }
    fn stop_scan(&mut self) { if let Some(flag)=&self.stop { flag.store(true,Ordering::Relaxed); self.status="درخواست توقف ارسال شد…".into(); } }
    fn poll_events(&mut self, ctx:&egui::Context) {
        let mut finished=false;
        if let Some(rx)=&self.receiver {
            for event in rx.try_iter() { match event {
                UiEvent::StatusText(s)=>self.status=s,
                UiEvent::Progress(p)=>self.progress=p,
                UiEvent::OpenPortFound(p)=>{ self.open_count+=1; self.open_ports.insert(0,p); if self.open_ports.len()>5000 { self.open_ports.truncate(5000); } },
                UiEvent::ProxyUpdated(p)=>{ if let Some(old)=self.proxies.iter_mut().find(|x|x.ip==p.ip&&x.port==p.port) { *old=p; } else { self.proxies.insert(0,p); } if self.proxies.len()>5000 {self.proxies.truncate(5000);} },
                UiEvent::Counters{round,port_checked,port_total,open_total,proxy_total,flapping_total}=>{self.round=round;self.checked=port_checked;self.total=port_total;self.open_count=open_total;self.proxy_count=proxy_total;self.flapping=flapping_total;},
                UiEvent::Finished=>finished=true,
            }}
        }
        if finished { self.running=false; self.progress=100; self.status="عملیات به پایان رسید".into(); self.stop=None; }
        if self.running { ctx.request_repaint_after(std::time::Duration::from_millis(100)); }
    }
    fn card(ui:&mut egui::Ui,title:&str,value:String,sub:&str,accent:Color32) {
        Frame::group(ui.style()).inner_margin(16.0).show(ui,|ui|{
            ui.set_min_width(150.0); ui.label(RichText::new(title).color(ui.visuals().weak_text_color()).size(13.0)); ui.add_space(7.0);
            ui.label(RichText::new(value).size(27.0).strong().color(accent)); ui.add_space(4.0); ui.label(RichText::new(sub).size(11.0).color(ui.visuals().weak_text_color()));
        });
    }
    fn section(&self,ui:&mut egui::Ui,title:&str,subtitle:&str) { ui.label(RichText::new(title).size(22.0).strong()); ui.label(RichText::new(subtitle).size(12.0).color(ui.visuals().weak_text_color())); ui.add_space(14.0); }
    fn dashboard(&mut self,ui:&mut egui::Ui) {
        self.section(ui,"نمای کلی شبکه","وضعیت لحظه‌ای موتور اسکن و سرویس‌های شناسایی‌شده");
        ui.horizontal_wrapped(|ui|{
            Self::card(ui,"پورت‌های بررسی‌شده",self.checked.to_string(),"تعداد بررسی تا این لحظه",Color32::from_rgb(90,160,240));
            Self::card(ui,"پورت‌های باز",self.open_count.to_string(),"سرویس‌های شناسایی‌شده",Color32::from_rgb(65,190,135));
            Self::card(ui,"پروکسی‌های معتبر",self.proxy_count.to_string(),"پروکسی‌های تأییدشده",Color32::from_rgb(175,135,245));
            Self::card(ui,"موارد ناپایدار",self.flapping.to_string(),"تغییر وضعیت در مانیتورینگ",Color32::from_rgb(235,165,75));
        });
        ui.add_space(18.0);
        Frame::group(ui.style()).inner_margin(18.0).show(ui,|ui|{
            ui.horizontal(|ui|{ui.label(RichText::new("وضعیت عملیات").strong().size(16.0));ui.with_layout(Layout::right_to_left(Align::Center),|ui|{let c=if self.running{Color32::from_rgb(70,190,130)}else{ui.visuals().weak_text_color()};ui.label(RichText::new(if self.running{"● در حال اجرا"}else{"● متوقف"}).color(c));});});
            ui.add_space(10.0); ui.add(egui::ProgressBar::new(self.progress as f32/100.0).desired_height(12.0).show_percentage()); ui.add_space(6.0);
            ui.label(&self.status); ui.label(RichText::new(format!("دور {}  •  {} از {} هدف بررسی شده",self.round,self.checked,self.total)).color(ui.visuals().weak_text_color()).size(12.0));
        });
        ui.add_space(16.0);
        ui.horizontal(|ui|{if ui.add_enabled(!self.running,egui::Button::new(RichText::new("▶  شروع اسکن").strong()).fill(Color32::from_rgb(35,145,105)).min_size(Vec2::new(145.0,38.0))).clicked(){self.start_scan();} if ui.add_enabled(self.running,egui::Button::new("■  توقف اسکن").min_size(Vec2::new(120.0,38.0))).clicked(){self.stop_scan();} if ui.button("مشاهده نتایج ←").clicked(){self.page=Page::Results;}});
        ui.add_space(18.0); ui.label(RichText::new("آخرین پورت‌های باز").strong().size(16.0)); self.port_table(ui,6);
    }
    fn scanner(&mut self,ui:&mut egui::Ui) {
        self.section(ui,"اسکنر شبکه","آدرس‌ها و محدوده‌های مجاز خود را برای بررسی وارد کنید.");
        Frame::group(ui.style()).inner_margin(18.0).show(ui,|ui|{
            ui.label(RichText::new("آدرس‌های هدف").strong()); ui.add(egui::TextEdit::multiline(&mut self.targets).desired_rows(5).hint_text("هر IP، دامنه یا CIDR در یک خط").desired_width(f32::INFINITY));
            ui.add_space(12.0);ui.label(RichText::new("پورت‌ها").strong());ui.text_edit_singleline(&mut self.ports);ui.label(RichText::new("نمونه: 22 80 443  •  بازه: 1-1000").size(11.0).color(ui.visuals().weak_text_color()));
            ui.add_space(12.0);ui.label(RichText::new("نوع عملیات").strong());egui::ComboBox::from_id_source("scan_mode").selected_text(["هوشمند (اسکن + بررسی پروکسی)","فقط اسکن پورت","فقط بررسی پروکسی","مانیتورینگ دوره‌ای"][self.mode]).show_ui(ui,|ui|{for (i,n) in ["هوشمند (اسکن + بررسی پروکسی)","فقط اسکن پورت","فقط بررسی پروکسی","مانیتورینگ دوره‌ای"].iter().enumerate(){ui.selectable_value(&mut self.mode,i,*n);}});
            ui.add_space(12.0);ui.horizontal(|ui|{ui.label("همزمانی پورت");ui.add(egui::Slider::new(&mut self.port_concurrency,4..=1000));ui.label(self.port_concurrency.to_string());});
            ui.horizontal(|ui|{ui.label("همزمانی پروکسی");ui.add(egui::Slider::new(&mut self.proxy_concurrency,4..=400));ui.label(self.proxy_concurrency.to_string());});
            ui.horizontal(|ui|{ui.label("مهلت اتصال (ms)");ui.add(egui::Slider::new(&mut self.timeout,100..=10000));ui.label(self.timeout.to_string());});
            ui.add_space(14.0);ui.horizontal(|ui|{if ui.add_enabled(!self.running,egui::Button::new("▶ شروع اسکن").fill(Color32::from_rgb(35,145,105))).clicked(){self.start_scan();}if ui.add_enabled(self.running,egui::Button::new("■ توقف").fill(Color32::from_rgb(165,65,65))).clicked(){self.stop_scan();}});
        });
    }
    fn port_table(&self,ui:&mut egui::Ui,limit:usize) {
        egui::ScrollArea::vertical().max_height(380.0).show(ui,|ui|{
            egui::Grid::new("ports_grid").striped(true).min_col_width(90.0).show(ui,|ui|{
                for h in ["آدرس IP","پورت","سرویس","تأخیر","بنر"] {ui.label(RichText::new(h).strong());} ui.end_row();
                for p in self.open_ports.iter().filter(|p|self.search.is_empty()||p.ip.to_string().contains(&self.search)||p.port.to_string().contains(&self.search)||p.service.to_lowercase().contains(&self.search.to_lowercase())).take(limit) {
                    ui.monospace(p.ip.to_string());ui.monospace(p.port.to_string());ui.label(&p.service);ui.label(format!("{} ms",p.tcp_ms));ui.label(RichText::new(&p.banner).size(11.0));ui.end_row();
                }
            });
            if self.open_ports.is_empty(){ui.label(RichText::new("هنوز نتیجه‌ای ثبت نشده است.").color(ui.visuals().weak_text_color()));}
        });
    }
    fn proxies_page(&mut self,ui:&mut egui::Ui) {
        self.section(ui,"مانیتور پروکسی","وضعیت پروکسی‌های شناسایی‌شده و پایداری اتصال");
        ui.horizontal(|ui|{ui.label("جست‌وجو");ui.text_edit_singleline(&mut self.search);});
        egui::ScrollArea::vertical().show(ui,|ui|{egui::Grid::new("proxy_grid").striped(true).show(ui,|ui|{
            for h in ["آدرس","پروتکل","IP خروجی","تأخیر","آپ‌تایم","وضعیت"]{ui.label(RichText::new(h).strong());}ui.end_row();
            for p in self.proxies.iter().filter(|p|self.search.is_empty()||p.ip.to_string().contains(&self.search)) {
                ui.monospace(p.proxy_str());ui.label(&p.proto);ui.monospace(&p.exit_ip);ui.label(format!("{} ms",p.avg_ms));ui.label(format!("{}%",p.uptime_pct()));ui.label(if p.online{"● آنلاین"}else{"● آفلاین"});ui.end_row();
            }
        });
        if self.proxies.is_empty(){ui.label("هنوز پروکسی معتبری یافت نشده است.");}
        });
    }
    fn results(&mut self,ui:&mut egui::Ui) {
        self.section(ui,"نتایج اسکن","خروجی‌های زنده موتور اسکن؛ فایل‌ها در پوشه output ذخیره می‌شوند.");
        ui.horizontal(|ui|{ui.label("فیلتر");ui.text_edit_singleline(&mut self.search);ui.label(format!("{} نتیجه",self.open_ports.len()));});
        self.port_table(ui,5000);
        ui.add_space(10.0);ui.label(RichText::new("output/open_ports.txt  •  output/verified_proxies.txt  •  output/verified_proxies.csv").size(11.0).color(ui.visuals().weak_text_color()));
    }
    fn settings(&mut self,ui:&mut egui::Ui) {
        self.section(ui,"تنظیمات ظاهری","شخصی‌سازی محیط برنامه");
        Frame::group(ui.style()).inner_margin(18.0).show(ui,|ui|{
            ui.horizontal(|ui|{ui.label("پوسته برنامه");if ui.selectable_label(self.dark,"تاریک").clicked(){self.dark=true;}if ui.selectable_label(!self.dark,"روشن").clicked(){self.dark=false;}});
            ui.separator();ui.label("رابط کاربری با egui ساخته شده و به WebView2 نیاز ندارد.");ui.label("در ویندوز، فونت Segoe UI برای نمایش فارسی در اولویت قرار می‌گیرد.");ui.label("تنظیمات در این نسخه اولیه هنوز در فایل پیکربندی ذخیره نمی‌شوند.");
        });
    }
}
impl eframe::App for NetworkManagerApp {
    fn update(&mut self,ctx:&egui::Context,_frame:&mut eframe::Frame) {
        self.poll_events(ctx);
        ctx.set_visuals(if self.dark {egui::Visuals::dark()} else {egui::Visuals::light()});
        egui::SidePanel::right("navigation").exact_width(218.0).frame(Frame::side_top_panel(&ctx.style()).inner_margin(16.0)).show(ctx,|ui|{
            ui.vertical_centered(|ui|{ui.add_space(8.0);ui.label(RichText::new("NETworkManager").size(19.0).strong());ui.label(RichText::new("PRO  •  RUST EDITION").size(10.0).color(ui.visuals().weak_text_color()));ui.add_space(26.0);});
            for p in [Page::Dashboard,Page::Scanner,Page::Proxies,Page::Results,Page::Settings] {
                let selected=self.page==p;
                let b=egui::Button::new(RichText::new(format!("{}     {}",p.icon(),p.title())).size(14.0).color(if selected{Color32::from_rgb(100,190,160)}else{ui.visuals().text_color()})).fill(if selected{ui.visuals().selection.bg_fill}else{Color32::TRANSPARENT}).min_size(Vec2::new(180.0,40.0));
                if ui.add(b).clicked(){self.page=p;}
            }
            ui.with_layout(Layout::bottom_up(Align::Min),|ui|{ui.separator();ui.label(RichText::new("نسخه 4.2.0 • پیش‌نمایش egui").size(10.0).color(ui.visuals().weak_text_color()));ui.label(if self.running{"● اسکن فعال"}else{"○ آماده"});});
        });
        egui::TopBottomPanel::top("topbar").exact_height(58.0).show(ctx,|ui|{
            ui.horizontal_centered(|ui|{ui.add_space(8.0);ui.label(RichText::new(self.page.title()).strong().size(17.0));ui.with_layout(egui::Layout::right_to_left(Align::Center),|ui|{ui.label(RichText::new("● موتور Rust").color(Color32::from_rgb(75,185,135)).size(12.0));ui.separator();if ui.button(if self.dark{"☀ روشن"}else{"☾ تاریک"}).clicked(){self.dark=!self.dark;}});});
        });
        egui::CentralPanel::default().frame(Frame::central_panel(&ctx.style()).inner_margin(egui::Margin::same(22.0))).show(ctx,|ui|{
            egui::ScrollArea::vertical().show(ui,|ui|match self.page {Page::Dashboard=>self.dashboard(ui),Page::Scanner=>self.scanner(ui),Page::Proxies=>self.proxies_page(ui),Page::Results=>self.results(ui),Page::Settings=>self.settings(ui)});
            if !self.toast.is_empty(){ui.add_space(8.0);ui.label(RichText::new(&self.toast).color(Color32::from_rgb(95,190,145)));}
        });
    }
}
fn configure_fonts(ctx:&egui::Context) {
    let mut fonts=FontDefinitions::default();
    #[cfg(target_os="windows")]
    { if let Ok(bytes)=std::fs::read("C:/Windows/Fonts/segoeui.ttf") { fonts.font_data.insert("segoe-ui".into(),FontData::from_owned(bytes));fonts.families.get_mut(&FontFamily::Proportional).unwrap().insert(0,"segoe-ui".into()); } }
    #[cfg(target_os="linux")]
    { for path in ["/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf","/usr/share/fonts/truetype/noto/NotoSansArabic-Regular.ttf"] { if let Ok(bytes)=std::fs::read(path) {fonts.font_data.insert("system-fa".into(),FontData::from_owned(bytes));fonts.families.get_mut(&FontFamily::Proportional).unwrap().insert(0,"system-fa".into());break;} } }
    ctx.set_fonts(fonts);
}
