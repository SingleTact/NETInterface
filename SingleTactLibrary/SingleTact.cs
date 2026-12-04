//-----------------------------------------------------------------------------
//  Copyright (c) 2015 Pressure Profile Systems
//
//  Licensed under the MIT license. This file may not be copied, modified, or
//  distributed except according to those terms.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Threading;

namespace SingleTactLibrary
{
    public partial class SingleTact : Component
    {
        private ArduinoSingleTactDriver arduino_;
        private SingleTactFrame lastFrame_;
        private bool isFirst = true;
        private UInt32 startTime = 0;
        public bool isUSB = false;
        private byte i2cAddress_ = 0x04;
        private int itr_ = 0;
        public bool isConnected;
        public bool isCalibrated;
        public byte firmwareVersion;

        public SingleTact()
        {
            InitializeComponent();
        }

        public SingleTact(IContainer container)
        {
            container.Add(this);
            InitializeComponent();
        }

        /// <summary>
        /// Start the SingleTact, using an Arduino Interface Object
        /// </summary>
        /// <param name="arduino">Arduino Interface</param>
        /// <returns>true if successful; false otherwise.</returns>
        public bool Initialise(ArduinoSingleTactDriver arduino)
        {
            arduino_ = arduino;

            if (!PullSettingsFromHardware())
                return false;

            isUSB = arduino_.isUSB;
            isConnected  = false;
            isCalibrated = (Settings.Calibrated == 1) ? true : false;
            firmwareVersion = Settings.FirmwareVersion;
            return true;
        }

        /// <summary>
        /// Write local copy of settings to sensor's flash
        /// </summary>
        public void PushSettingsToHardware()
        {
            if (!TryPushSettingsToHardware())
                MessageBox.Show("Failed to write settings or wait for the sensor to settle.",
                    "Sensor settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private bool TryPushSettingsToHardware()
        {
            const int PacketSize = 16;
            int checksumSize = Settings.FirmwareVersion > 1 && Settings.FirmwareVersion < 255 ? 1 : 0;
            byte checksum = 0;
            byte[] toSend = new byte[PacketSize];
            for (int j = 0; j < PacketSize - checksumSize; j++)
            {
                toSend[j] = Settings.SettingsRaw[j];
                checksum += toSend[j];
            }
            if (checksumSize > 0)
                toSend[PacketSize - checksumSize] = checksum;
            if (!arduino_.WriteToMainRegister(toSend, 0, i2cAddress_))
                return false;

            Thread.Sleep(50); // Allow the settings write and sensor restart.
            return WaitForSensorStartup();
        }

        private bool WaitForSensorStartup()
        {
            // Firmware re-tares after its first 100 conversions. A USB write
            // acknowledgment only confirms transfer, not completion of that tare.
            const int SettlingConversions = 128;
            Stopwatch timeout = Stopwatch.StartNew();
            int previousCounter = -1;
            int freshConversions = 0;
            while (timeout.ElapsedMilliseconds < 3000)
            {
                byte[] sample = arduino_.ReadFromMainRegister(128, 6, i2cAddress_);
                if (sample == null || sample.Length != ArduinoSingleTactDriver.TIMESTAMP_SIZE + 6)
                    return false;
                int counter = (sample[ArduinoSingleTactDriver.TIMESTAMP_SIZE] << 8)
                    | sample[ArduinoSingleTactDriver.TIMESTAMP_SIZE + 1];
                if (previousCounter >= 0)
                {
                    int step = (counter - previousCounter) & 0xFFFF;
                    // Count fresh conversions, not reads of a held sample. A
                    // reset/large jump starts a new window; normal wrap is valid.
                    freshConversions = step <= SettlingConversions
                        ? freshConversions + step : 0;
                }
                previousCounter = counter;
                if (counter >= SettlingConversions && freshConversions >= SettlingConversions)
                {
                    // A restarted conversion counter may equal a cached frame.
                    lastFrame_ = null;
                    itr_ = 0;
                    return PullSettingsFromHardware();
                }
                Thread.Sleep(10);
            }
            return false;
        }

        public void resetTimeStamp()
        {
            isFirst = true;
        }
        /// <summary>
        /// Pull settings from sensor flash (updating local copy)
        /// </summary>
        /// <returns>true if completely successful; otherwise false.</returns>
        public bool PullSettingsFromHardware()
        {
            byte[] settings = new byte[SingleTactParameters.ParamLocation];
            byte[] parameters = new byte[128 - SingleTactParameters.ParamLocation];

            for (int i = 0; i < 4; i++)  //We need to do this over 4 transfers
            {
                byte[] newByteData = arduino_.ReadFromMainRegister((byte)(i * 32), 32, i2cAddress_);  //Read 32 bytes from main register

                if (null == newByteData)
                    return false;

                for (int j = 0; j < 32; j++)
                {
                    if (i * 32 + j < SingleTactParameters.ParamLocation)
                        settings[i * 32 + j] = newByteData[j + ArduinoSingleTactDriver.TIMESTAMP_SIZE];
                    else
                        parameters[j - 16] = newByteData[j + ArduinoSingleTactDriver.TIMESTAMP_SIZE]; //Last half packet is parameters
                }
            }

            Settings.SettingsRaw = settings;
            Parameters.ParametersRaw = parameters;

            return true;
        }

        /// <summary>
        /// Read sensor for new pressure measurement
        /// </summary>
        /// <returns>New frame if one is available</returns>
        public SingleTactFrame ReadSensorData()
        {
            //Sample read code - reading sensor data
            byte[] newByteData = arduino_.ReadFromMainRegister(128, 6, i2cAddress_);  //Read 6 bytes of sensor from location 128 in main register
            if (null != newByteData)
            {
                UInt16 itr = (UInt16)((newByteData[0 + ArduinoSingleTactDriver.TIMESTAMP_SIZE] << 8) + newByteData[1 + ArduinoSingleTactDriver.TIMESTAMP_SIZE]);

                if (itr_ == itr && lastFrame_ != null)
                {
                    return lastFrame_;
                }
                itr_ = itr;

                UInt32 timeStampRaw = (UInt32)((newByteData[0] << 24) + (newByteData[1] << 16) + (newByteData[2] << 8) + newByteData[3]);
                if (isFirst == true)
                {
                    isFirst = false;
                    startTime = timeStampRaw;
                }
                timeStampRaw -= startTime;
                double timeStamp = (double)timeStampRaw / 10000.0; //10kHz clock

                UInt16[] sensorData = new UInt16[(int)(newByteData.Length - ArduinoSingleTactDriver.TIMESTAMP_SIZE - 4) / 2];

                //Do it manually to avoid confusion with Endianess - Windows is little, sensor is big.
                //ToDo find a more elegent solution!
                for (int i = 0; i < sensorData.Length; i++)
                {
                    sensorData[i] = (UInt16)((newByteData[2 * i + 4 + ArduinoSingleTactDriver.TIMESTAMP_SIZE] << 8) + newByteData[2 * i + 5 + ArduinoSingleTactDriver.TIMESTAMP_SIZE]);
                }

                SingleTactFrame toReturn = new SingleTactFrame(sensorData, timeStamp);
                lastFrame_ = toReturn.DeepClone(); // keep a local copy of the last frame, used in taring
                return toReturn;
            }
            else  // USB has been unplugged
            {
                return null;
            }

        }

        /// <summary>
        /// Reset baseline of all elements
        /// </summary>
        /// <returns>true if successful; false otherwise.</returns>
        public bool Tare()
        {
            return TryPushSettingsToHardware();
        }

        /// <summary>
        /// I2C address used for communication - all sensors respond to 0x04 and their own specific address.
        /// </summary>
        public byte I2cAddressForCommunications
        {
            get
            {
                return i2cAddress_;
            }
            set
            {
                i2cAddress_ = value;
            }
        }


        /// <summary>
        /// Sensors settings
        /// </summary>
        public SingleTactSettings Settings = new SingleTactSettings();

        /// <summary>
        /// Sensor parameters
        /// </summary>
        public SingleTactParameters Parameters = new SingleTactParameters();


        /// <summary>
        /// Returns copy of SingleTact object
        /// </summary>
        public SingleTact Clone()
        {
            SingleTact clone = new SingleTact();
            clone.arduino_ = this.arduino_;
            clone.lastFrame_ = this.lastFrame_;
            clone.isFirst = this.isFirst;
            clone.startTime = this.startTime;
            clone.i2cAddress_ = this.i2cAddress_;
            clone.itr_ = this.itr_;
            clone.isConnected = this.isConnected;
            clone.isCalibrated = this.isCalibrated;
            return clone;
        }
    }
}
