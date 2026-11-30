// WPF 工程的隐式 using 不含 System.IO / System.Net.Http，这里统一补上，
// 顺便把 Core 的三个命名空间全局引入，省掉每个页面里的重复 using。
global using System.IO;
global using System.Net.Http;
global using CULauncher.Core;
global using CULauncher.Core.Models;
global using CULauncher.Core.Services;
