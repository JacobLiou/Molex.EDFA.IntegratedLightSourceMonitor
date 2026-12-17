using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Forms;
using System.IO;
using UDL2_ServerLib;
using System.Runtime.InteropServices;
using System.Windows;

namespace WindowsFormsApplication1
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }
        
        static bool Stop_flag =false;
        static UDL2_Engine Engine = null;
        static UDL2_OSA OSA_UDL = null;
        static UDL2_WM WM_UDL = null;
        static UDL2_OPM OPM_UDL = null;
        static UDL2_OSW OSW_Box_UDL = null;

        static double first_wave;
        static double last_wave;
        static int WP_num;      
        static double WM_Wave_Delta;
        static double OSA_Wave_Delta;
        static double OSA_Power_Delta;
        static double OSA_SNR_Min;
        static double OSA_Flatness_Max;
        static double OPM_Power_Max;
        static double OPM_Power_Delta;
        static double OPM_IN1_IL;
        static double spec_WDL;
        static double[] waveplan = new double[500];
       
        static int SW_Source_Position;//四代开关盒SW1的位置
        static int total_test_time;
        private void button2_Click(object sender, EventArgs e)
        {
            string errMsg=" ";           
            if (comboBox4.Text.Contains('h'))
            {
                progressBar1.Maximum = 60 * int.Parse(comboBox4.Text.Replace('h', ' '));
                total_test_time= 60 * int.Parse(comboBox4.Text.Replace('h', ' '));
            }
            else
            {
                progressBar1.Maximum = int.Parse(comboBox4.Text.Replace('m', ' '));
                total_test_time= int.Parse(comboBox4.Text.Replace('m', ' '));
            }

            if (comboBox2.Text == "")
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Please choose source position");
                }
                else
                {
                    MessageBox.Show("请选择四代开关盒源端");
                }          
                return;
            }

            SW_Source_Position = Convert.ToInt32(comboBox2.Text.Replace('S', '0'));
            waveplan_import(SW_Source_Position, out WP_num, out waveplan, out first_wave,
            out last_wave, out WM_Wave_Delta, out OSA_Wave_Delta, out OSA_Power_Delta,
            out OSA_SNR_Min, out OSA_Flatness_Max, out OPM_Power_Max, out OPM_Power_Delta,
            out OPM_IN1_IL, out spec_WDL);

            try
            {
                Engine = new UDL2_Engine();
                WM_UDL = new UDL2_WM();//波长计
                OSW_Box_UDL = new UDL2_OSW();// 四代开关盒SW     
                OSA_UDL = new UDL2_OSA();//OSA   
                OPM_UDL = new UDL2_OPM();//OPM 光功率计 
                if (comboBox1.Text == "WM---Multi Wave")
                {
                    Engine.LoadConfiguration(Environment.CurrentDirectory + "\\config\\UDL_WM.xml");
                }
                else if (comboBox1.Text == "OSA---Multi Wave")
                {
                    Engine.LoadConfiguration(Environment.CurrentDirectory + "\\config\\UDL_OSA.xml");
                }
                else if (comboBox1.Text == "OPM---Multi Wave")
                {
                    Engine.LoadConfiguration(Environment.CurrentDirectory + "\\config\\UDL_OPM.xml");
                }
                else if (comboBox1.Text == "WDL---SW Box VOA1")
                {
                    Engine.LoadConfiguration(Environment.CurrentDirectory + "\\config\\UDL_OSA.xml");
                }
                else if (comboBox1.Text == "Accuracy---SW Box VOA1")
                {
                    Engine.LoadConfiguration(Environment.CurrentDirectory + "\\config\\UDL_OPM.xml");
                }
                else
                {
                    return;
                }
                if (!GetMessage(ref errMsg))
                {
                    MessageBox.Show(errMsg);
                    return;
                }
                Engine.SetDebugLogFile(Environment.CurrentDirectory + "\\config\\log.txt");
                //加载UDL log文件
                if (!GetMessage(ref errMsg))
                {
                    MessageBox.Show(errMsg);
                    return;
                }
                Engine.OpenEngine();
                if (!GetMessage(ref errMsg))
                {
                    MessageBox.Show(errMsg);
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("UDL2 error:" + ex.Message);
                return;
            }
            button2.Enabled = false;//设置start button按钮禁用  
           


            BackgroundWorker worker = new BackgroundWorker();
            if (comboBox1.Text == "WM---Multi Wave")
            {
                worker.DoWork += button_Click_WM;
            }
            else if (comboBox1.Text == "OSA---Multi Wave")
            {
                worker.DoWork += button_Click_OSA;
            }
            else if (comboBox1.Text == "OPM---Multi Wave")
            {
                worker.DoWork += button_Click_OPM;
            }
            else if (comboBox1.Text == "WDL---SW Box VOA1")
            {
                worker.DoWork += button_Click_WDL;
            }
            else
            {
                worker.DoWork += button_Click_Accuracy;
            }        
            worker.WorkerReportsProgress = true;
            worker.ProgressChanged += BGWorker_ProgressChanged;
            worker.RunWorkerCompleted += BGWorker_Completed;
            worker.RunWorkerAsync();
            
        }
        private void BGWorker_Completed(object sender, RunWorkerCompletedEventArgs e)//终止或者完成后会进入
        {
            int returnvalue = (int)e.Result;
            progressBar1.Value = total_test_time;//显示完成
            button2.Enabled = true;//设置start button按钮可以使用
            if(returnvalue==0)
            {
                button4.BackColor = System.Drawing.Color.Red;
                button4.Text = "Failed";
            }
            else
            {
                button4.BackColor = System.Drawing.Color.Green;
                button4.Text = "Passed";
            }
            ReleaseCom(OPM_UDL);
            OPM_UDL = null;
            ReleaseCom(OSW_Box_UDL);
            OSW_Box_UDL = null;
            ReleaseCom(OSA_UDL);
            OSA_UDL = null;
            ReleaseCom(WM_UDL);
            WM_UDL = null;
            ReleaseCom(Engine);
            Engine = null;
        }
        private void BGWorker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {           
            string data = e.UserState.ToString()+"\n";
            progressBar1.Value = e.ProgressPercentage;                   
            richTextBox1.AppendText(data);
            richTextBox1.ScrollToCaret();           
        }
        private void button_Click_WM(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker bgWorker = sender as BackgroundWorker;
            FileStream fs;
            StreamWriter sw;
            FileStream fs2;
            StreamReader sw2;
            string data = null;          
            DateTime dtNow = DateTime.Now;
            string start_time = dtNow.Year + "-" + dtNow.Month + "-" + dtNow.Day + "-" + dtNow.Hour + "-" + dtNow.Minute;                                       
            string[] arrayLine = null;
            int index = 0;
            double max_wave_delta_by_test = 0;           
            double[] m_pdblWL = new double[5000];
            double[] m_pdblSignalPower = new double[5000];        
            int m_plWLCount = 0;
                      
            fs = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_WM_test.csv", FileMode.Create, FileAccess.Write);
            sw = new StreamWriter(fs, Encoding.UTF8);
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSSelection(1, 8);//SW1切到对应的光源位置8保证安全
            Thread.Sleep(1000);
            if (comboBox3.Text == "English")
            {
                MessageBox.Show("SW1 has been switched to S8, please short-circuit In1 Out1");
            }
            else
            {
                MessageBox.Show("SW1已经切换到S8，请把In1 Out1 短接");
            }
            OSW_Box_UDL.SetLDSSelection(1, SW_Source_Position);//SW1切到对应的光源位置
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSToMonPath(1, 1);//SW4切到0   
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSToDutOut(1, 1);//SW3切到1                            
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSToDutIn(1, 1);//SW2切到1                          
            Thread.Sleep(1000);
            WM_UDL.SetWMParameters(1, 1, Convert.ToInt32(first_wave - 5), Convert.ToInt32(last_wave) + 5, 10.0, 5.0);
            Thread.Sleep(1000);
            WM_UDL.ExecuteWMSingleSweep(1);
            //波长精度只需要测试扫描一次即可                            
            WM_UDL.GetWMChResult(1, out m_plWLCount, out m_pdblWL[0], out m_pdblSignalPower[0]);
            Thread.Sleep(1000);
            data = "sweep times,item,";
            for (int j = 0; j < m_plWLCount; j++)
            {
                data += Convert.ToString(j + 1);
                data += ",";
            }
            sw.WriteLine(data);
            data = "1,wavelength,";
            for (int j = 0; j < m_plWLCount; j++)
            {
                data += Convert.ToString(m_pdblWL[j]);//写入波长计扫描出来的波长数据
                data += ",";
            }
            sw.WriteLine(data);
            sw.Close();
            fs.Close();
            fs2 = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_WM_test.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if (index > 0)
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组                       
                    max_wave_delta_by_test = Math.Abs(waveplan[0] - Convert.ToDouble(arrayLine[2]));
                    for (int j = 2; j < 2 + WP_num; j++)
                    {
                        if (Math.Abs(waveplan[j - 2] - Convert.ToDouble(arrayLine[j])) > max_wave_delta_by_test)
                        {
                            max_wave_delta_by_test = Math.Abs(waveplan[j - 2] - Convert.ToDouble(arrayLine[j]));
                        }
                    }
                }
                index++;
            }
            sw2.Close();
            fs2.Close();
            OSW_Box_UDL.SetLDSSelection(1, 8);//SW1切到对应的光源位置8保证安全
            Thread.Sleep(500);
            if (comboBox3.Text == "English")
            {
                MessageBox.Show("SW1 has been switched to S8, please restore In1 Out1 to its original position");
            }
            else
            {
                MessageBox.Show("SW1已经切换到S8，请把In1 Out1 还原到原来位置");
            }
            if (m_plWLCount != WP_num)
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Error:multi wave number," + Convert.ToString(WP_num) +
                   ",actual," + Convert.ToString(m_plWLCount) + ",Wrong");
                }
                else
                {
                    MessageBox.Show("错误:多波数量设置值," + Convert.ToString(WP_num) +
                  ",测试值," + Convert.ToString(m_plWLCount) + ",不对");
                }
                e.Result = 0;//0表示失败
                return;
            }

            else if (max_wave_delta_by_test > WM_Wave_Delta)
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Error:Maximum wavelength delta by test:" + Convert.ToString(max_wave_delta_by_test) + "nm,over Spec specified value:" +
                       Convert.ToString(WM_Wave_Delta) + "nm");
                }
                else
                {
                    MessageBox.Show("错误:波长测试最大delta:" + Convert.ToString(max_wave_delta_by_test) + "nm,超过spec固定值" +
                        Convert.ToString(WM_Wave_Delta) + "nm");
                }
                e.Result = 0;//0表示失败
                return;
            }
            else
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Test passed,maximum accuracy for multiple wavelengths" + Convert.ToString(max_wave_delta_by_test) + "nm");
                }
                else
                {
                    MessageBox.Show("测试通过,多波波长最大精度" + Convert.ToString(max_wave_delta_by_test) + "nm");
                }
                e.Result = 1;//1表示成功
            }
           
        }
        private void button_Click_OSA(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker bgWorker = sender as BackgroundWorker;         
            string message;                                   
            FileStream fs;
            StreamWriter sw;
            FileStream fs2;
            StreamReader sw2;
            string data = null;
            int sweep_times = 0;
            DateTime dtNow = DateTime.Now;
            string start_time = dtNow.Year + "-" + dtNow.Month + "-" + dtNow.Day + "-" + dtNow.Hour + "-" + dtNow.Minute;           
            DateTime dtNow2;
            TimeSpan ts;
            int spend_time;           
            string[] arrayLine = null;
            int index = 0;         
            double min_power;
            double max_power;
            double[] m_pdblWL = new double[5000];
            double[] m_pdblSignalPower = new double[5000];
            double[] m_pdblOSNR = new double[5000];
            double[] m_pdblRBW = new double[5000];
            int m_plWLCount = 0;
            int OSA_point_number = 5 * Convert.ToInt32(last_wave - first_wave + 10) * 10 + 1;//0.1 nm分辨率;
            string filedate;
            double single_power_delta;
            double single_wave_delta;
                        
            fs = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_OSA_test.csv", FileMode.Create, FileAccess.Write);
            sw = new StreamWriter(fs, Encoding.UTF8);
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(500);
            OSW_Box_UDL.SetLDSSelection(1, SW_Source_Position);//SW1切到对应的光源位置
            Thread.Sleep(500);
            OSW_Box_UDL.SetLDSToMonPath(1, 2);//SW4切到1                
            Thread.Sleep(500);
            OSA_UDL.SetTraceActive(1, (sbyte)'A');//设置A曲线active
            Thread.Sleep(500);
            OSA_UDL.SetTraceState(1, (sbyte)'A', 1);//设置A曲线写入
            Thread.Sleep(500);
            OSA_UDL.InitWDMTest(1, Convert.ToInt32(first_wave - 5), Convert.ToInt32(last_wave + 5), 0.1,
                OSA_point_number);//初始化WDM参数
            Thread.Sleep(500);
            for (sweep_times = 0; sweep_times < 5; sweep_times++)
            {
                OSW_Box_UDL.SetVOAAttenuation(1, 1, 10 * sweep_times);
                Thread.Sleep(1000);
                OSA_UDL.ExecuteSweep(1);//执行一次扫描
                Thread.Sleep(1000);
                OSA_UDL.GetWDMChResult(1, out m_pdblWL[0], out m_pdblSignalPower[0],
                    out m_pdblOSNR[0], out m_pdblRBW[0], out m_plWLCount);
                if (m_plWLCount != WP_num)//得到波长数量对比
                {
                    if (comboBox3.Text == "English")
                    {
                        MessageBox.Show("Error:multi wave number:" + Convert.ToString(WP_num) +
                         "Actual" + Convert.ToString(m_plWLCount) + "Wrong");
                    }
                    else
                    {
                        MessageBox.Show("错误:多波数量设置值" + Convert.ToString(WP_num) +
                        "测试值" + Convert.ToString(m_plWLCount) + "不对");
                    }
                    e.Result = 0;//0表示失败
                    return;
                }
                min_power = m_pdblSignalPower[0];
                max_power = m_pdblSignalPower[0];
                for (int j = 0; j < m_plWLCount; j++)
                {
                    if (m_pdblSignalPower[j] > max_power)
                    {
                        max_power = m_pdblSignalPower[j];
                    }
                    if (m_pdblSignalPower[j] < min_power)
                    {
                        min_power = m_pdblSignalPower[j];
                    }
                }
                if (max_power - min_power > OSA_Flatness_Max)//测试VOA=0,10,20,30,40db的平坦度
                {
                    if (comboBox3.Text == "English")
                    {
                        MessageBox.Show("Error:Multi wave testing flatness" + Convert.ToString(max_power - min_power) + "dB greater than spec" +
                            Convert.ToString(OSA_Flatness_Max) + "dB");
                    }
                    else
                    {
                        MessageBox.Show("Error:多波测试平坦度" + Convert.ToString(max_power - min_power) + "dB 大于设定值" +
                            Convert.ToString(OSA_Flatness_Max) + "dB");
                    }
                    e.Result = 0;//0表示失败
                    return;
                }
            }
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 10);//VOA1设置10db保安全
            Thread.Sleep(500);
            sweep_times = 0;
            while (true)
            {
                dtNow2 = DateTime.Now;
                ts = dtNow2 - dtNow;
                spend_time = Convert.ToInt32(ts.TotalMinutes);
                if (spend_time >= total_test_time)
                {
                    break;
                }
                message = "This is:" + sweep_times.ToString() + " times excuted";
                bgWorker.ReportProgress(spend_time, message);
                if (Stop_flag == true)
                {
                    break;
                }
                //上报已经扫描的次数给GUI                    
                OSA_UDL.ExecuteSweep(1);
                Thread.Sleep(1000);
                OSA_UDL.GetWDMChResult(1, out m_pdblWL[0], out m_pdblSignalPower[0],
                    out m_pdblOSNR[0], out m_pdblRBW[0], out m_plWLCount);
                if (sweep_times == 0)
                {
                    data = "sweep times,item,time,";
                    for (int j = 0; j < m_plWLCount; j++)
                    {
                        data += Convert.ToString(j + 1);
                        data += ",";
                    }
                    sw.WriteLine(data);
                }
                for (int items = 0; items < 3; items++)
                {

                    data = Convert.ToString(sweep_times + 1);
                    data += ",";
                    if (items == 0)
                    {
                        data += "wavelength,";
                    }
                    if (items == 1)
                    {
                        data += "Power,";
                    }
                    if (items == 2)
                    {
                        data += "SNR,";
                    }
                    filedate = dtNow2.Year + "-" + dtNow2.Month + "-" + dtNow2.Day + "-" + dtNow2.Hour + "-" + dtNow2.Minute + "-" + dtNow2.Second;
                    data += filedate;
                    data += ",";
                    for (int j = 0; j < m_plWLCount; j++)
                    {
                        if (items == 0)
                        {
                            data += Convert.ToString(m_pdblWL[j]);//写入OSA扫描出来的波长数据
                        }
                        if (items == 1)
                        {
                            data += Convert.ToString(m_pdblSignalPower[j]);//写入OSA扫描出来的功率数据
                        }
                        if (items == 2)
                        {
                            data += Convert.ToString(m_pdblOSNR[j]);//写入OSA扫描出来的SNR数据
                        }
                        data += ",";
                    }
                    sw.WriteLine(data);
                }
                sweep_times++;
            }
            sw.Close();
            fs.Close();
            fs2 = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_OSA_test.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if ((index > 0) && (index % 3 == 1))//第2行
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组
                                                       // dtColumns = arrayLine.Length;//列的个数   
                    for (int j = 3; j < WP_num + 3; j++)
                    {
                        if (Math.Abs(waveplan[j - 3] - Convert.ToDouble(arrayLine[j])) > OSA_Wave_Delta)
                        //超过OSA_Wave_Delta fail
                        {
                            if (comboBox3.Text == "English")
                            {
                                MessageBox.Show("Error:Setting wavelength " + Convert.ToString(waveplan[j - 3]) + "nm,actual wavelength" +
                                Convert.ToString(arrayLine[j]) + "nm");
                            }
                            else
                            {
                                MessageBox.Show("错误:设置波长" + Convert.ToString(waveplan[j - 3]) + "nm,测试波长" +
                                Convert.ToString(arrayLine[j]) + "nm");
                            }
                            e.Result = 0;//0表示失败
                            return;
                        }
                    }
                }
                else if ((index > 0) && (index % 3 == 0))//第4行
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组
                                                       //dtColumns = arrayLine.Length;//列的个数   
                    for (int j = 3; j < 3 + WP_num; j++)
                    {
                        if (Convert.ToDouble(arrayLine[j]) < OSA_SNR_Min)//小于40db SNR fail
                        {
                            if (comboBox3.Text == "English")
                            {
                                MessageBox.Show("Error:Multi Wave SNR" + Convert.ToString(arrayLine[j]) +
                                " less than setting value" + Convert.ToString(OSA_SNR_Min) + "dB");
                            }
                            else
                            {
                                MessageBox.Show("错误:多波测试SNR" + Convert.ToString(arrayLine[j]) +
                                "小于设定值" + Convert.ToString(OSA_SNR_Min) + "dB");
                            }
                            e.Result = 0;//0表示失败
                            return;
                        }
                    }
                }

                index++;
            }
            sw2.Close();
            fs2.Close();

            single_power_delta = get_max_value_stable(Environment.CurrentDirectory + "\\data\\" + start_time + "_OSA_test.csv",
                "Power", WP_num);//得到单波最大抖动
            single_wave_delta = get_max_value_stable(Environment.CurrentDirectory + "\\data\\" + start_time + "_OSA_test.csv",
             "wavelength", WP_num);//得到单波波长最大抖动

            if (single_power_delta > OSA_Power_Delta || single_wave_delta > OSA_Wave_Delta)
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Error: Maximum jitter of single wave power" + Convert.ToString(single_power_delta) +
                        "dB,greater than" + Convert.ToString(OSA_Power_Delta)
                        + "Maximum jitter of single wave length" + Convert.ToString(single_wave_delta) + "nm,over" +
                        Convert.ToString(OSA_Wave_Delta)); ;
                }
                else
                {
                    MessageBox.Show("错误:单波功率最大抖动" + Convert.ToString(single_power_delta) +
                        "dB,超过" + Convert.ToString(OSA_Power_Delta)
                        + "单波波长最大抖动" + Convert.ToString(single_wave_delta) + "nm,超过" +
                        Convert.ToString(OSA_Wave_Delta));
                }
                e.Result = 0;//0表示失败
                return;
            }
            else
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Test passed: Single wave maximum power jitter" + Convert.ToString(single_power_delta)
                        + "dB" + " Maximum jitter of single wave length" + Convert.ToString(single_wave_delta) + "nm");
                }
                else
                {
                    MessageBox.Show("测试通过:单波最大功率抖动" + Convert.ToString(single_power_delta) + " dB " +
                        "单波最大波长抖动" + Convert.ToString(single_wave_delta) + "nm");
                }
                e.Result = 1;//1表示成功
            }
           
        }
        private void button_Click_OPM(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker bgWorker = sender as BackgroundWorker;
            string message;        
            FileStream fs;
            StreamWriter sw;
            FileStream fs2;
            StreamReader sw2;
            string data = null;
            int sweep_times = 0;
            DateTime dtNow = DateTime.Now;
            string start_time = dtNow.Year + "-" + dtNow.Month + "-" + dtNow.Day + "-" + dtNow.Hour + "-" + dtNow.Minute;
            //获取当前时间年月日时分
            DateTime dtNow2;
            TimeSpan ts;
            int spend_time;
            string[] arrayLine = null;
            int index = 0;           
            double min_power;
            double max_power;                              
            string filedate;                                              
            double m_power_opm = 0;
            double power_delta;
            double[] powerlist = new double[1000000];//最大100万次数据

            fs = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_OPM_test.csv", FileMode.Create, FileAccess.Write);
            sw = new StreamWriter(fs, Encoding.UTF8);
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(500);
            OSW_Box_UDL.SetLDSToMonPath(1, 1);//SW4 切换为0
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSSelection(1, SW_Source_Position);//SW1切到对应的光源位置
            Thread.Sleep(1000);
            OPM_UDL.SetAverageTime(1, 100);//设置100ms采样时间
            Thread.Sleep(500);
            OPM_UDL.SetWavelength(1, (first_wave + last_wave) / 2);//波长设置中间值
            Thread.Sleep(500);
            OPM_UDL.SetUnit(1, 0);//设置 dbm
            Thread.Sleep(500);
            OPM_UDL.SetRangeMode(1, 1);//设置自动挡
            Thread.Sleep(500);
            while (true)
            {
                dtNow2 = DateTime.Now;
                ts = dtNow2 - dtNow;
                spend_time = Convert.ToInt32(ts.TotalMinutes);
                if (spend_time >= total_test_time)
                {
                    break;
                }
                //给GUI上报扫描次数
                message = "This is:" + sweep_times.ToString() + " times excuted";
                bgWorker.ReportProgress(spend_time, message);
                if (Stop_flag == true)
                {
                    break;
                }
                if (sweep_times == 0)
                {
                    data = "sweep times,time,Power/dbm,";
                    sw.WriteLine(data);
                }
                OPM_UDL.GetPower(1, out m_power_opm);
                Thread.Sleep(1000);
                data = Convert.ToString(sweep_times + 1);
                data += ",";
                filedate = dtNow2.Year + "-" + dtNow2.Month + "-" + dtNow2.Day + "-" + dtNow2.Hour + "-" + dtNow2.Minute + "-" + dtNow2.Second;
                data += filedate;
                data += ",";
                data += Convert.ToString(m_power_opm);//写入OPM扫描出来的波长数据
                data += ",";
                sw.WriteLine(data);
                sweep_times++;
            }
            sw.Close();
            fs.Close();
            fs2 = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_OPM_test.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);
            index = 0;
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if (index > 0)
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组,去除头尾空格
                    powerlist[index - 1] = Convert.ToDouble(arrayLine[2]);
                }
                index++;
            }
            min_power = powerlist[0];
            max_power = powerlist[0];
            for (int i = 0; i < index - 1; i++)
            {
                if (powerlist[i] < min_power)
                {
                    min_power = powerlist[i];
                }
                if (powerlist[i] > max_power)
                {
                    max_power = powerlist[i];
                }
            }
            power_delta = max_power - min_power;
            for (int i = 0; i < index - 1; i++)
            {
                if (powerlist[i] + OPM_IN1_IL + 20.0 < OPM_Power_Max)//测试最大入光功率是否满足需求
                {
                    if (comboBox3.Text == "English")
                    {
                        MessageBox.Show("Error:Multi wave total power test value" +
                            Convert.ToString(min_power + OPM_IN1_IL + 20.0)
                            + " dbm less than spec" + Convert.ToString(OPM_Power_Max) + "dBm");
                    }
                    else
                    {
                        MessageBox.Show("错误:多波总功率测试值:" + Convert.ToString(min_power + OPM_IN1_IL + 20.0)
                            + " dbm小于规定值" + Convert.ToString(OPM_Power_Max) + "dBm");
                    }
                    e.Result = 0;//0表示失败              
                    return;
                }
            }
            if (power_delta > OPM_Power_Delta)
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Error:Multi wave total power jitter" + Convert.ToString(OPM_Power_Delta) +
                        "dB" + "greater than" + Convert.ToString(OPM_Power_Delta) + "dB");
                }
                else
                {
                    MessageBox.Show("错误:多波总功率抖动大于" + Convert.ToString(OPM_Power_Delta) + "dB");
                }
                e.Result = 0;//0表示失败
                return;
            }
            if (comboBox3.Text == "English")
            {
                MessageBox.Show("Test passed: Multi wave total power jitter" + Convert.ToString(power_delta) + "dB" +
                ",maximum multi wave total power to IN1" + Convert.ToString(min_power + OPM_IN1_IL + 20.0) + "dBm");
            }
            else
            {
                MessageBox.Show("测试通过:多波总功率抖动" + Convert.ToString(power_delta) + "dB" +
                ",多波总功率到IN1最大是" + Convert.ToString(min_power + OPM_IN1_IL + 20.0) + "dBm");
            }
            e.Result = 1;//1表示OK
        }
        private void button_Click_WDL(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker bgWorker = sender as BackgroundWorker;
         
            FileStream fs;
            StreamWriter sw;
            FileStream fs2;
            StreamReader sw2;
            string data = null;
            int sweep_times = 0;
            DateTime dtNow = DateTime.Now;
            string start_time = dtNow.Year + "-" + dtNow.Month + "-" + dtNow.Day + "-" + dtNow.Hour + "-" + dtNow.Minute;
       
            string[] arrayLine = null;
            int index = 0;        
            double[] m_pdblWL = new double[5000];
            double[] m_pdblSignalPower = new double[5000];
            double[] m_pdblOSNR = new double[5000];
            double[] m_pdblRBW = new double[5000];
            int m_plWLCount = 0;
            int OSA_point_number = 5 * Convert.ToInt32(last_wave - first_wave + 10) * 10 + 1;//0.1 nm分辨率;          
            double[] m_pdblSignalPower_voa0 = new double[5000];//存储VOA=0 db的时候power               
            double max_delta, min_delta;
            double WDL = 0;
           
            fs = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_WDL_test.csv", FileMode.Create, FileAccess.Write);
            sw = new StreamWriter(fs, Encoding.UTF8);
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSSelection(1, SW_Source_Position);//SW1切到对应的光源位置
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSToMonPath(1, 2);//SW4切到1                
            Thread.Sleep(500);
            OSA_UDL.SetTraceActive(1, (sbyte)'A');//设置A曲线active
            Thread.Sleep(500);
            OSA_UDL.SetTraceState(1, (sbyte)'A', 1);//设置A曲线写入
            Thread.Sleep(500);
            OSA_UDL.InitWDMTest(1, Convert.ToInt32(first_wave - 5), Convert.ToInt32(last_wave + 5), 0.1, OSA_point_number);//初始化WDM参数
            Thread.Sleep(500);
            for (sweep_times = 0; sweep_times < 5; sweep_times++)
            {
                OSW_Box_UDL.SetVOAAttenuation(1, 1, 10 * sweep_times);//测试0,10,20,30,40dB VOA的WDL
                Thread.Sleep(1000);
                OSA_UDL.ExecuteSweep(1);//执行一次扫描
                Thread.Sleep(1000);
                OSA_UDL.GetWDMChResult(1, out m_pdblWL[0], out m_pdblSignalPower[0],
                    out m_pdblOSNR[0], out m_pdblRBW[0], out m_plWLCount);
                if (m_plWLCount != WP_num)
                {
                    if (comboBox3.Text == "English")
                    {
                        MessageBox.Show("Error:multi wave number:" + Convert.ToString(WP_num) +
                         "Actual" + Convert.ToString(m_plWLCount) + "Wrong");
                    }
                    else
                    {
                        MessageBox.Show("错误:多波数量设置值" + Convert.ToString(WP_num) +
                        "测试值" + Convert.ToString(m_plWLCount) + "不对");
                    }
                    e.Result = 0;//0表示失败
                    return;
                }
                if (sweep_times == 0)
                {
                    data = "VOA/dB,item,";
                    for (int j = 0; j < m_plWLCount; j++)
                    {
                        data += Convert.ToString(j + 1);
                        data += ",";
                        m_pdblSignalPower_voa0[j] = m_pdblSignalPower[j];//得到VOA=0db的时候的power与后续做对比得到WDL
                    }
                    sw.WriteLine(data);
                }
                for (int items = 0; items < 2; items++)
                {
                    data = Convert.ToString(10 * sweep_times);
                    data += ",";
                    if (items == 0)
                    {
                        data += "wavelength,";
                    }
                    if (items == 1)
                    {
                        data += "Power,";
                    }

                    for (int j = 0; j < m_plWLCount; j++)
                    {
                        if (items == 0)
                        {
                            data += Convert.ToString(m_pdblWL[j]);//写入OSA扫描出来的波长数据
                        }
                        if (items == 1)
                        {
                            data += Convert.ToString(m_pdblSignalPower[j]);//写入OSA扫描出来的功率数据
                        }
                        data += ",";
                    }
                    sw.WriteLine(data);
                }
            }
            sw.Close();
            fs.Close();
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(500);
            fs2 = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_WDL_test.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);
            WDL = 0;
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if ((index > 2) && (index % 2 == 0))//第4行
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组
                                                       // dtColumns = arrayLine.Length;//列的个数   
                    max_delta = m_pdblSignalPower_voa0[0] - Convert.ToDouble(arrayLine[2]) - 10 * (index / 2 - 1);
                    min_delta = m_pdblSignalPower_voa0[0] - Convert.ToDouble(arrayLine[2]) - 10 * (index / 2 - 1);
                    for (int j = 2; j < WP_num + 2; j++)
                    {
                        if (m_pdblSignalPower_voa0[j - 2] - Convert.ToDouble(arrayLine[j]) - 10 * (index / 2 - 1) < min_delta)
                        {
                            min_delta = m_pdblSignalPower_voa0[j - 2] - Convert.ToDouble(arrayLine[j]) - 10 * (index / 2 - 1);
                        }
                        if (m_pdblSignalPower_voa0[j - 2] - Convert.ToDouble(arrayLine[j]) - 10 * (index / 2 - 1) > max_delta)
                        {
                            max_delta = m_pdblSignalPower_voa0[j - 2] - Convert.ToDouble(arrayLine[j]) - 10 * (index / 2 - 1);
                        }
                    }
                    if (max_delta - min_delta > WDL)
                    {
                        WDL = max_delta - min_delta;
                    }

                }
                index++;
            }

            sw2.Close();
            fs2.Close();
            if (WDL > spec_WDL)
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Error:Multi wave WDL maximum" + Convert.ToString(WDL) + "dB greater than spec" +
                        Convert.ToString(spec_WDL) + "dB");
                }
                else
                {
                    MessageBox.Show("错误:多波测试WDL最大值" + Convert.ToString(WDL) +
                        "dB大于规定值" + Convert.ToString(spec_WDL) + "dB");
                }
                e.Result = 0;//0表示失败
                return;
            }
            else
            {
                if (comboBox3.Text == "English")
                {
                    MessageBox.Show("Test passed: WDL maximum value" + Convert.ToString(WDL) + "dB");
                }
                else
                {
                    MessageBox.Show("测试通过:WDL最大值" + Convert.ToString(WDL) + "dB");
                }
            }
            e.Result = 1;//1表示OK
        }
        private void button_Click_Accuracy(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker bgWorker = sender as BackgroundWorker;         
          
            FileStream fs;
            StreamWriter sw;
            FileStream fs2;
            StreamReader sw2;
            string data = null;            
            DateTime dtNow = DateTime.Now;
            string start_time = dtNow.Year + "-" + dtNow.Month + "-" + dtNow.Day + "-" + dtNow.Hour + "-" + dtNow.Minute;
            //获取当前时间年月日时分           
       
            string[] arrayLine = null;
            int index = 0;                                                                        
            double m_power_opm = 0;           
            double[] powerlist = new double[1000000];//最大100万次数据

            fs = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_Accuracy_test.csv", FileMode.Create, FileAccess.Write);
            sw = new StreamWriter(fs, Encoding.UTF8);
            OSW_Box_UDL.SetVOAAttenuation(1, 1, 20);//VOA1设置20db保安全
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSToMonPath(1, 1);//SW4 切换为0
            Thread.Sleep(1000);
            OSW_Box_UDL.SetLDSSelection(1, SW_Source_Position);//SW1切到对应的光源位置
            Thread.Sleep(1000);
            OPM_UDL.SetAverageTime(1, 100);//设置100ms采样时间
            Thread.Sleep(1000);
            OPM_UDL.SetWavelength(1, (first_wave + last_wave) / 2);//波长设置中间值
            Thread.Sleep(1000);
            OPM_UDL.SetUnit(1, 0);//设置 dbm
            Thread.Sleep(1000);
            OPM_UDL.SetRangeMode(1, 1);//设置自动挡
            Thread.Sleep(1000);
            data = "VOA/dB,Power/dbm,";
            sw.WriteLine(data);
            for (int j = 0; j < 700; j++)
            {
                OSW_Box_UDL.SetVOAAttenuation(1, 1, j / 10.0);//VOA1设置20db保安全
                Thread.Sleep(1000);
                OPM_UDL.GetPower(1, out m_power_opm);
                Thread.Sleep(500);
                data = Convert.ToString(j / 10.0);
                data += ",";
                data += Convert.ToString(m_power_opm);//写入OPM扫描出来的波长数据
                data += ",";
                sw.WriteLine(data);
            }
            sw.Close();
            fs.Close();
            fs2 = new FileStream(Environment.CurrentDirectory + "\\data\\" + start_time + "_Accuracy_test.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);
            index = 0;
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if (index > 0)
                {
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组,去除头尾空格
                    powerlist[index - 1] = Convert.ToDouble(arrayLine[1]);
                }
                index++;
            }
            for (int j = 0; j < 699; j++)
            {
                if ((powerlist[j + 1] - powerlist[j] < -0.05) || (powerlist[j + 1] - powerlist[j] > -0.18))
                {
                    if (comboBox3.Text == "English")
                    {
                        MessageBox.Show("Error: 4th SW Box VOA1 monotonicity is bad");
                    }
                    else
                    {
                        MessageBox.Show("错误:四代开关盒VOA1不单调");
                    }
                    e.Result = 0;//0表示失败    
                    return;
                }
            }
            if (comboBox3.Text == "English")
            {
                MessageBox.Show("Test passed:4th SW Box VOA1 monotonicity is OK");
            }
            else
            {
                MessageBox.Show("测试通过:四代开关盒VOA1单调性OK");
            }
            e.Result = 1;//1表示OK
        }
        private void ReleaseCom(object obj)
        {
            int result = 0;
            do
            {
                if (obj != null)
                    result = Marshal.ReleaseComObject(obj);
            } while (result > 0);
        }
        public static bool GetMessage(ref string msg)
        {
            try
            {
                string result = "";
                sbyte[] sbMsg = new sbyte[1024];
                byte[] bMsg = new byte[1024];
                Engine.GetLastErrorMessage(out sbMsg[0], 1024);
                for (int i = 0; i < 1024; i++)
                {
                    bMsg[i] = (byte)sbMsg[i];
                }
                result = System.Text.Encoding.Default.GetString(bMsg);
                if (result.Length > 0)
                {
                    result = result.Substring(0, result.IndexOf('\0'));
                    if (result.Length >= 8)
                    {
                        if (result.Substring(0, 8) == "NO ERROR")
                            return true;
                        else
                        {
                            msg = result;
                            return false;
                        }
                    }
                    else
                        return false;
                }
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return false;
            }
        }

        public static double get_max_value_stable(string filename, string strflag,int ch_num)
        {
            FileStream fs2;
            StreamReader sw2;
            double[] wave_delta = new double[500];//不超过500个波长
            double max1, min1;
            string[] arrayLine = null;
            int index2 = 0;
            int index = 0;
            int j = 0;
            double[] wave = new double[500];
            for (int i = 0; i < ch_num; i++)//找到每个波长的相应的最大值减去最小值
            {
                wave = new double[500];             
                index = 0;
                j = 0;
                fs2 = new FileStream(filename, FileMode.Open, FileAccess.Read);
                sw2 = new StreamReader(fs2, Encoding.UTF8);
                while (!sw2.EndOfStream)
                {                  
                    if (index > 0)
                    {
                        var line = sw2.ReadLine();                       
                        arrayLine = line.Trim().Split(',');//分隔字符串，返回数组
                        if (arrayLine[1] == strflag)
                        {
                            wave[j++] = Convert.ToDouble(arrayLine[i+3]);
                        }
                    }
                    index++;
                }
                sw2.Close();
                fs2.Close();
                findMinMax(wave, j, out max1, out min1);
                wave_delta[index2++] = max1 - min1;
            }
            findMinMax(wave_delta, ch_num, out max1, out min1);
            return max1;
        }
        public static void findMinMax(double[] arr, int len, out double max, out double min)
        {
            max = arr[0];
            min = arr[0];
            for (int i = 1; i < len; i++)
            {
                if (arr[i] > max)
                {
                    max = arr[i];
                }
                if (arr[i] < min)
                {
                    min = arr[i];
                }
            }
        }
        private static void waveplan_import(int Port_ID,out int WP_num,out double[] wavelist2,out double First_wave,
            out double Last_wave,out double WM_Wave_Delta,out double OSA_Wave_Delta, out double OSA_Power_Delta,
            out double OSA_SNR_Min,out double OSA_Flatness_Max,out double OPM_Power_Max,out double OPM_Power_Delta,
            out double OPM_IN1_IL,out double spec_WDL)//解析csv配置文件
        {
            FileStream fs2;
            StreamReader sw2;
            string[] arrayLine = null;
            int value_index = 0;       
            double[] wavelist = new double[500];
            WP_num = 0;
            First_wave = 0;
            Last_wave = 0;
            WM_Wave_Delta = 0;
            OSA_Wave_Delta = 0;
            OSA_Power_Delta = 0;
            OSA_SNR_Min = 0;
            OSA_Flatness_Max = 0;
            OPM_Power_Max = 0;
            OPM_Power_Delta = 0;
            OPM_IN1_IL = 0;
            spec_WDL = 0;
            int index = 0;
            fs2 = new FileStream(Environment.CurrentDirectory + "\\config\\waveplan.csv", FileMode.Open, FileAccess.Read);
            sw2 = new StreamReader(fs2, Encoding.UTF8);                      
            while (!sw2.EndOfStream)
            {
                var line = sw2.ReadLine();
                if (index == Port_ID)
                {                   
                    arrayLine = line.Trim().Split(',');//分隔字符串，返回数组                                                        
                    WP_num = Convert.ToInt32(arrayLine[1]);
                    WM_Wave_Delta = Convert.ToDouble(arrayLine[2]);
                    OSA_Wave_Delta = Convert.ToDouble(arrayLine[3]);
                    OSA_Power_Delta = Convert.ToDouble(arrayLine[4]);
                    OSA_SNR_Min = Convert.ToDouble(arrayLine[5]);
                    OSA_Flatness_Max = Convert.ToDouble(arrayLine[6]);
                    OPM_Power_Max = Convert.ToDouble(arrayLine[7]);
                    OPM_Power_Delta = Convert.ToDouble(arrayLine[8]);
                    OPM_IN1_IL = Convert.ToDouble(arrayLine[9]);
                    spec_WDL = Convert.ToDouble(arrayLine[10]);
                    First_wave = Convert.ToDouble(arrayLine[11]);
                    Last_wave= Convert.ToDouble(arrayLine[WP_num + 10]);                                   
                    for (int j = 11; j < WP_num+11; j++)
                    {
                        wavelist[value_index] = Convert.ToDouble(arrayLine[j]);
                        value_index++;                       
                    }                    
                }
                index++;             
            }            
            wavelist2 = wavelist;
            fs2.Close();
            sw2.Close();
        }
        private void button1_Click(object sender, EventArgs e)
        {
            //string computername;
            //computername = System.Environment.MachineName;   
            DateTime now = DateTime.Now;               
            object objLock = new object();
            try
            {
                lock (objLock)
                {
                    ;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }                      
        }

        private void button1_Click_1(object sender, EventArgs e)
        {
            Stop_flag = true;//终止测试，专门适用于"OSA---Multi Wave"与"OPM---Multi Wave"
            //button4.BackColor = System.Drawing.Color.Red;
           // button4.Text = "Running";
        }

      
    }
}
